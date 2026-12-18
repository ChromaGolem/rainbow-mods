using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Text.RegularExpressions;
using RainbowAnalyticsSDK;
using RainbowAnalyticsSDK.Core;
using RainbowAnalyticsSDK.Internal;

namespace RainbowAnalytics.Mods
{
    /// <summary>One registered mod: its own client (its own key, queue file and session), sharing the install id.</summary>
    internal sealed class ModSession : IClientObserver
    {
        internal const int MaxErrorsPerSession = 25;
        private static readonly Regex ModKey = new Regex("^rbm_[0-9a-f]{32}$");
        private static readonly Regex GameKey = new Regex("^[0-9a-f]{32}$|^[0-9a-f]{40}$");

        internal readonly RainbowMod Handle;
        internal readonly LoadedMod Mod;
        internal readonly RainbowClient Client;
        private readonly HashSet<Assembly> _assemblies = new HashSet<Assembly>();
        private readonly HashSet<string> _harmonyIds = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        private HashSet<string> _typeNames;
        private readonly HashSet<string> _errors = new HashSet<string>();
        private readonly object _lock = new object();
        private int _sentModsVersion = -1;
        private DateTime? _pausedUntilUtc;
        private bool _started;

        private ModSession(RainbowMod handle, LoadedMod mod, RainbowClient client)
        {
            Handle = handle;
            Mod = mod;
            Client = client;
            foreach (var assembly in mod.Assemblies ?? new List<Assembly>()) if (assembly != null) _assemblies.Add(assembly);
            // The registering object's assembly only when the loader named none: it may be the loader's own (an IModInfo)
            if (_assemblies.Count == 0 && handle.Assembly != null)
            {
                _assemblies.Add(handle.Assembly);
                mod.Assemblies.Add(handle.Assembly);
            }
            foreach (var id in mod.HarmonyIds ?? new List<string>()) if (!string.IsNullOrEmpty(id)) _harmonyIds.Add(id);
            // Mods often patch under their own id
            if (!string.IsNullOrEmpty(mod.Id)) _harmonyIds.Add(mod.Id);
        }

        /// <summary>Checks the key, finds the mod on the loader and builds its client. Null (with a warning) when the key can't work.</summary>
        internal static ModSession Create(RainbowMod handle, IRainbowModHost host, FileStore shared, GameThreadQueue work, ILog log)
        {
            string key = handle.Key;
            bool modKey = ModKey.IsMatch(key);
            if (!modKey && !(GameKey.IsMatch(key) && !string.IsNullOrEmpty(handle.Options.SecretKey)))
            {
                log.Warning("[Rainbow Analytics] " + Describe(handle) + " registered with \"" + Shorten(key) +
                            "\", which isn't a mod key. Copy the key that starts with rbm_ from your mod's settings on rainbowanalytics.gg.");
                return null;
            }

            LoadedMod mod = null;
            try { mod = host.ModFor(handle.Owner); } catch (Exception e) { log.Warning("[Rainbow Analytics] Couldn't look up the registering mod: " + e.Message); }
            if (mod == null) mod = FromAssembly(handle.Owner is string ? null : handle.Assembly);
            if (mod.Assemblies == null) mod.Assemblies = new List<Assembly>();
            if (string.IsNullOrEmpty(handle.ModId)) handle.ModId = mod.Id;
            if (string.IsNullOrEmpty(handle.ModId) && handle.Owner is string ownerId) handle.ModId = ownerId;
            if (string.IsNullOrEmpty(handle.Version)) handle.Version = mod.Version;
            if (string.IsNullOrEmpty(handle.Version)) handle.Version = "0.0.0";

            var options = new ClientOptions
            {
                Host = string.IsNullOrEmpty(handle.Options.Host) ? RainbowAnalyticsInfo.DefaultHost : handle.Options.Host.TrimEnd('/'),
                GameKey = key,
                // Mod keys sign with themselves (the server checks it when present); nothing secret ships
                SecretKey = modKey ? key : handle.Options.SecretKey,
                Development = host.IsDevelopment,
                MaxErrorsPerSession = MaxErrorsPerSession,
                PendingFilePath = Path.Combine(host.DataFolder, "unsent-" + Safe(handle.ModId) + ".json"),
                QuitSendTimeoutMs = 2000,
                DetectCrashes = false,
                // Mod keys have no remote configs; an ordinary game's keys (testing) still fetch them
                RemoteConfigs = !modKey,
            };
            var device = DotnetPlatform.ReadDevice(new RainbowOptions(), handle.Version);
            var client = new RainbowClient(options, device, new WebRequestTransport(work), new ModStore(shared, key), log)
            {
                Background = job => System.Threading.ThreadPool.QueueUserWorkItem(_ => job()),
                // No frame loop to measure and nothing about the player's PC beyond the OS
                TrackHardware = false,
            };
            client.Performance.TrackFps = false;
            client.Performance.TrackMemory = false;
            client.ConnectionType = "lan";
            var session = new ModSession(handle, mod, client);
            client.Observer = session;
            client.Annotate = session.Annotate;
            return session;
        }

        internal static LoadedMod FromAssembly(Assembly assembly)
        {
            var mod = new LoadedMod();
            if (assembly == null) return mod;
            try
            {
                var name = assembly.GetName();
                mod.Id = mod.Name = name.Name;
                string version = assembly.GetCustomAttributes(typeof(AssemblyInformationalVersionAttribute), false)
                                         .OfType<AssemblyInformationalVersionAttribute>().FirstOrDefault()?.InformationalVersion;
                if (!string.IsNullOrEmpty(version) && version.IndexOf('+') > 0) version = version.Substring(0, version.IndexOf('+'));
                mod.Version = string.IsNullOrEmpty(version) ? name.Version?.ToString(3) : version;
                mod.Assemblies.Add(assembly);
            }
            catch (Exception) { }
            return mod;
        }

        internal string Name => !string.IsNullOrEmpty(Mod.Name) ? Mod.Name : Handle.ModId;

        // ─── Attribution lookups ──────────────────────────────────

        internal bool Owns(Assembly assembly) => assembly != null && _assemblies.Contains(assembly);

        internal bool HasHarmonyId(string id) => !string.IsNullOrEmpty(id) && _harmonyIds.Contains(id);

        internal bool HasType(string fullName)
        {
            if (_typeNames == null)
            {
                var names = new HashSet<string>();
                foreach (var assembly in _assemblies)
                {
                    Type[] types;
                    try { types = assembly.GetTypes(); }
                    catch (ReflectionTypeLoadException e) { types = e.Types ?? new Type[0]; }
                    catch (Exception) { types = new Type[0]; }
                    foreach (var type in types) if (type != null && type.FullName != null) names.Add(type.FullName);
                }
                _typeNames = names;
            }
            foreach (string candidate in Attribution.NestedCandidates(fullName))
                if (_typeNames.Contains(candidate)) return true;
            return false;
        }

        // ─── Sending ─────────────────────────────────────────────

        internal bool Started { get { lock (_lock) return _started; } }

        internal bool CanSend(bool usage) => RainbowModCore.Allowed(usage);

        /// <summary>Starts the client (session start) the first time anything may be sent. Core thread or caller, under the core's lock.</summary>
        internal void EnsureStarted()
        {
            lock (_lock)
            {
                if (_started) return;
                _started = true;
            }
            // Only called once sending is allowed: undo an earlier "not allowed" before the session starts
            ApplySwitches(true, DateTime.UtcNow);
            Client.Start();
        }

        internal void Usage(Action<RainbowClient> track)
        {
            if (!CanSend(usage: true)) return;
            RainbowModCore.WithCore(() => EnsureStarted());
            try { track(Client); }
            catch (Exception e) { RainbowModCore.Warn(Name + ": " + e.Message); }
        }

        internal void Do(Action<RainbowClient> change)
        {
            try { change(Client); }
            catch (Exception e) { RainbowModCore.Warn(Name + ": " + e.Message); }
        }

        internal void Breadcrumb(string text)
        {
            if (string.IsNullOrEmpty(text)) return;
            Client.Breadcrumbs.AddNote(Scrub.Text(text));
        }

        internal void ReportOwn(Exception exception, string message)
        {
            string text = exception != null ? Attribution.SafeToString(exception) : message;
            if (string.IsNullOrEmpty(text)) return;
            RainbowModCore.Deliver(new List<Attribution.Match> { new Attribution.Match { Session = this, Via = "self" } },
                                   text, RAErrorSeverity.Error);
        }

        /// <summary>Sends an error now (consent already checked). Each distinct message once per session, up to 25.</summary>
        internal void SendError(string text, RAErrorSeverity severity, string via)
        {
            lock (_lock)
            {
                if (_errors.Count >= MaxErrorsPerSession || !_errors.Add(text)) return;
            }
            EnsureStarted();
            Client.TrackError(severity, text, new Dictionary<string, object> { ["rainbow_attributed_by"] = via });
        }

        // ─── Every event: host game, loader, mod list ─────────────

        private void Annotate(string category, Dictionary<string, object> e)
        {
            var context = RainbowModCore.Context;
            if (context == null) return;
            e["host_game"] = context.HostGame;
            if (!string.IsNullOrEmpty(context.HostGameVersion)) e["host_game_version"] = context.HostGameVersion;
            e["loader"] = context.Loader;
            if (!string.IsNullOrEmpty(context.LoaderVersion)) e["loader_version"] = context.LoaderVersion;
            if (!string.IsNullOrEmpty(Handle.ModId)) e["mod_id"] = Handle.ModId;
            if (string.IsNullOrEmpty(context.ModpackHash)) return;
            e["modpack_hash"] = context.ModpackHash;
            // The whole list on session start and whenever it changed since this mod last sent it
            lock (_lock)
            {
                if (category != "user" && _sentModsVersion == context.Version) return;
                _sentModsVersion = context.Version;
            }
            e["mods"] = context.Mods;
        }

        // ─── Rate limits (the server answers 200 with rate_limited) ───

        public void Queued(string json) { }
        public void Refused(string reason) { }

        public void Answered(IList<string> batch, long code, string body)
        {
            if (code != 200 || string.IsNullOrEmpty(body) || body.IndexOf("rate_limited", StringComparison.Ordinal) < 0) return;
            double seconds = 60;
            try
            {
                if (Json.Read(body) is Dictionary<string, object> answer)
                {
                    if (!(answer.TryGetValue("rate_limited", out object limited) && limited is bool yes && yes)) return;
                    if (answer.TryGetValue("retry_after", out object retry)) seconds = Convert.ToDouble(retry, CultureInfo.InvariantCulture);
                }
            }
            catch (Exception) { }
            seconds = Math.Max(5, Math.Min(seconds, 6 * 3600));
            lock (_lock) _pausedUntilUtc = DateTime.UtcNow.AddSeconds(seconds);
            // Keep queuing (bounded by the client), stop sending until then
            Client.SetSubmission(false, true);
        }

        /// <summary>Applies the player's switches and any rate-limit pause. Core thread.</summary>
        internal void ApplySwitches(bool allowed, DateTime nowUtc)
        {
            bool paused;
            lock (_lock)
            {
                if (_pausedUntilUtc.HasValue && nowUtc >= _pausedUntilUtc.Value) _pausedUntilUtc = null;
                paused = _pausedUntilUtc.HasValue;
            }
            if (!allowed)
            {
                if (Client.SubmissionEnabled || Client.CacheWhileDisabled)
                {
                    Client.SetSubmission(false, false);
                    Client.DiscardQueue();
                }
                return;
            }
            bool enable = !paused;
            if (Client.SubmissionEnabled != enable || Client.CacheWhileDisabled != paused) Client.SetSubmission(enable, paused);
        }

        internal bool Paused { get { lock (_lock) return _pausedUntilUtc.HasValue; } }

        private static string Describe(RainbowMod handle) =>
            handle.Assembly != null ? handle.Assembly.GetName().Name : (handle.ModId ?? "A mod");

        private static string Shorten(string key) => key.Length <= 8 ? key : key.Substring(0, 8) + "...";

        private static string Safe(string id)
        {
            var clean = Regex.Replace(id ?? "mod", "[^A-Za-z0-9._-]", "_");
            return clean.Length > 80 ? clean.Substring(0, 80) : clean;
        }
    }

    /// <summary>A mod's view of the shared state file: the install id is shared, everything else is kept per mod key.</summary>
    internal sealed class ModStore : IStore
    {
        internal const string InstallIdKey = "install_id";
        private readonly FileStore _shared;
        private readonly string _prefix;

        public ModStore(FileStore shared, string modKey)
        {
            _shared = shared;
            _prefix = "mod." + modKey + ".";
        }

        public string GetString(string key) => _shared.GetString(Map(key));
        public void SetString(string key, string value) => _shared.SetString(Map(key), value);
        public void Save() => _shared.Save();

        private string Map(string key) => key == RainbowClient.UserIdKey ? InstallIdKey : _prefix + key;
    }

    /// <summary>Takes the player's name out of file paths in stack traces and messages.</summary>
    internal static class Scrub
    {
        private static readonly Regex UserFolder = new Regex(@"(?i)([\\/](?:Users|home|Documents and Settings)[\\/])([^\\/\r\n:*?""<>|]+)", RegexOptions.Compiled);
        private static string _userName;

        public static string Text(string text)
        {
            if (string.IsNullOrEmpty(text)) return text;
            text = UserFolder.Replace(text, m => m.Groups[1].Value + "<user>");
            string name = UserName();
            if (name != null) text = Regex.Replace(text, @"(?<![A-Za-z0-9])" + Regex.Escape(name) + @"(?![A-Za-z0-9])", "<user>", RegexOptions.IgnoreCase);
            return text;
        }

        private static string UserName()
        {
            if (_userName != null) return _userName.Length >= 3 ? _userName : null;
            try { _userName = Environment.UserName ?? ""; } catch (Exception) { _userName = ""; }
            // Too short or too common to replace safely
            if (_userName.Length < 3 || _userName.Equals("user", StringComparison.OrdinalIgnoreCase) || _userName.Equals("root", StringComparison.OrdinalIgnoreCase) ||
                _userName.Equals("steamuser", StringComparison.OrdinalIgnoreCase) || _userName.Equals("deck", StringComparison.OrdinalIgnoreCase)) _userName = "";
            return _userName.Length >= 3 ? _userName : null;
        }
    }
}
