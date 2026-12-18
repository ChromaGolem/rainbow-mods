using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Reflection;
using BepInEx;
using BepInEx.Configuration;
using BepInEx.Logging;
using RainbowAnalytics.Mods.Unity;
#if BEPINEX6
using BepInEx.Unity.IL2CPP;
#else
using BepInEx.Bootstrap;
#endif

namespace RainbowAnalytics.Mods.BepInEx
{
    /// <summary>
    /// What BepInEx (5, or 6 for IL2CPP games) tells the core: the game, the plugins Chainloader
    /// loaded, and the player's switches in BepInEx/config/gg.rainbowanalytics.cfg, where every
    /// BepInEx player already turns plugins' settings on and off (or in a config manager).
    /// </summary>
    internal sealed class BepInExHost : IRainbowModHost
    {
        internal const string Guid = "gg.rainbowanalytics";
        internal const string Name = "Rainbow Analytics";

        private readonly ManualLogSource _log;
        private readonly ConfigEntry<bool> _crashReports;
        private readonly ConfigEntry<bool> _usageEvents;
        private readonly ConfigEntry<RainbowConsentMode> _mode;
        private readonly ConfigEntry<bool> _development;
        private readonly RainbowModSettings _settings = new RainbowModSettings();
        private string _dataFolder;

        /// <summary>Shows the notice or the question in game; null where the plugin can't draw (IL2CPP), which logs instead.</summary>
        internal Action<string, string> NoticeUi;
        internal Action<RainbowAskRequest, Action<RainbowAskAnswer>> AskUi;

        public BepInExHost(ConfigFile config, ManualLogSource log)
        {
            _log = log;
            _crashReports = config.Bind("Error reports", "Enabled", true,
                "Send error reports for mods that use Rainbow Analytics to their authors. Only errors that run through a mod's own code " +
                "are sent, with the game, loader and mod versions, your mod list, your OS and a random install id. No names, Steam ids or saves. " +
                "false turns everything off.");
            _usageEvents = config.Bind("Error reports", "UsageEvents", true,
                "Also send the anonymous usage events those mods record (settings chosen, features used). Needs Enabled.");
            _mode = config.Bind("Error reports", "Mode", DefaultMode,
                "Notice: send, with a one-time notice. Ask: send nothing until you say yes to a report.");
            _development = config.Bind("Development", "DevelopmentData", false,
                "For mod authors: mark this machine's events as development data, kept out of your mod's reports.");
        }

        private static RainbowConsentMode DefaultMode =>
#if RAINBOW_ASK_DEFAULT
            RainbowConsentMode.Ask;   // the Nexus Mods build: nothing is sent until the player says yes
#else
            RainbowConsentMode.Notice;
#endif

        public string StackKey => "bepinex";
        public string Loader => "bepinex";

        public string LoaderVersion
        {
            get
            {
                try
                {
                    var assembly = typeof(Paths).Assembly;
                    string version = assembly.GetCustomAttributes(typeof(AssemblyInformationalVersionAttribute), false)
                                             .OfType<AssemblyInformationalVersionAttribute>().FirstOrDefault()?.InformationalVersion;
                    if (string.IsNullOrEmpty(version)) version = assembly.GetName().Version?.ToString();
                    int plus = version?.IndexOf('+') ?? -1;
                    return plus > 0 ? version.Substring(0, plus) : version ?? "";
                }
                catch (Exception) { return ""; }
            }
        }

        public string HostGame => HostGames.SlugFor(Paths.ProcessName);
        public string HostGameVersion => UnityHooks.GameVersion;

        public string DataFolder
        {
            get
            {
                if (_dataFolder != null) return _dataFolder;
                // The game's own data folder: one install id per game install, shared by every mod-manager
                // profile, and never inside the config folder that r2modman shares in profile codes
                string root = UnityHooks.PersistentDataPath;
                if (string.IsNullOrEmpty(root)) root = Paths.CachePath;
                _dataFolder = Path.Combine(root, "RainbowAnalytics");
                return _dataFolder;
            }
        }

        public bool IsDevelopment => _development.Value || Debugger.IsAttached || UnityHooks.IsDebugBuild ||
                                     Environment.GetEnvironmentVariable("RAINBOW_DEVELOPMENT") == "1";

        public RainbowModSettings Settings
        {
            get
            {
                _settings.CrashReports = _crashReports.Value;
                _settings.UsageEvents = _usageEvents.Value;
                _settings.Mode = _mode.Value;
                return _settings;
            }
        }

        internal void TurnOff() => _crashReports.Value = false;

        // ─── Plugins ───────────────────────────────────────────────

        private static IEnumerable<PluginInfo> Plugins()
        {
#if BEPINEX6
            var chainloader = IL2CPPChainloader.Instance;
            return chainloader == null ? Enumerable.Empty<PluginInfo>() : chainloader.Plugins.Values.ToList();
#else
            return Chainloader.PluginInfos.Values.ToList();
#endif
        }

        public IReadOnlyList<LoadedMod> LoadedMods()
        {
            var loaded = AppDomain.CurrentDomain.GetAssemblies();
            return Plugins().Where(p => p?.Metadata != null).Select(p => ToMod(p, loaded)).ToList();
        }

        public LoadedMod ModFor(object mod)
        {
            var assembly = mod as Assembly ?? (mod as Type)?.Assembly ?? mod?.GetType().Assembly;
            var loaded = AppDomain.CurrentDomain.GetAssemblies();
            foreach (var plugin in Plugins())
            {
                if (plugin?.Metadata == null) continue;
                if (ReferenceEquals(plugin.Instance, mod)) return ToMod(plugin, loaded);
                var info = ToMod(plugin, loaded);
                if (assembly != null && info.Assemblies.Contains(assembly)) return info;
            }
            return null;
        }

        private static LoadedMod ToMod(PluginInfo plugin, Assembly[] loaded)
        {
            var mod = new LoadedMod
            {
                Id = plugin.Metadata.GUID,
                Name = plugin.Metadata.Name,
                Version = plugin.Metadata.Version?.ToString(),
                // BaseUnityPlugin's Logger is named after the plugin
                LogSource = plugin.Metadata.Name,
            };
            mod.HarmonyIds.Add(plugin.Metadata.GUID);
            Assembly assembly = null;
            try { assembly = plugin.Instance?.GetType().Assembly; } catch (Exception) { }
            if (assembly == null && !string.IsNullOrEmpty(plugin.Location))
                assembly = loaded.FirstOrDefault(a => SameFile(a, plugin.Location));
            if (assembly != null) mod.Assemblies.Add(assembly);
            return mod;
        }

        private static bool SameFile(Assembly assembly, string path)
        {
            try { return !assembly.IsDynamic && string.Equals(Path.GetFullPath(assembly.Location), Path.GetFullPath(path), StringComparison.OrdinalIgnoreCase); }
            catch (Exception) { return false; }
        }

        // ─── Telling the player ────────────────────────────────────

        public void ShowNotice(string title, string text)
        {
            string off = "To turn it off, set Enabled = false under [Error reports] in BepInEx/config/" + Guid + ".cfg (or in your mod manager's config editor).";
            _log.LogMessage(title + ": " + text + " " + off);
            NoticeUi?.Invoke(title, text + "\n\n" + off);
        }

        public void AskToSend(RainbowAskRequest request, Action<RainbowAskAnswer> answer)
        {
            if (AskUi != null) { AskUi(request, answer); return; }
            // No way to ask in game here: say how to allow it, and send nothing
            _log.LogMessage(request.Question + " " + request.Details + " To send reports, set Mode = Notice under [Error reports] in BepInEx/config/" + Guid + ".cfg.");
            answer(RainbowAskAnswer.No);
        }

        public void Log(RainbowLogLevel level, string text)
        {
            switch (level)
            {
                case RainbowLogLevel.Error: _log.LogError(text); break;
                case RainbowLogLevel.Warning: _log.LogWarning(text); break;
                default: _log.LogInfo(text); break;
            }
        }
    }

    /// <summary>
    /// Hears every BepInEx log line. Error and fatal lines (Unity's exceptions with their stack, a
    /// plugin's Logger.LogError, Chainloader's load failures) go to the core, which keeps the ones
    /// that run through a registered mod.
    /// </summary>
    internal sealed class RainbowLogListener : ILogListener
    {
#if BEPINEX6
        public LogLevel LogLevelFilter => LogLevel.Error | LogLevel.Fatal;
#endif

        public void LogEvent(object sender, LogEventArgs eventArgs)
        {
            try
            {
                if ((eventArgs.Level & (LogLevel.Error | LogLevel.Fatal)) == 0) return;
                string source = eventArgs.Source?.SourceName;
                if (source == BepInExHost.Name) return;
                if (eventArgs.Data is Exception exception) RainbowModCore.ReportException(exception, source);
                else RainbowModCore.ReportLog(eventArgs.Data?.ToString(), null, source);
            }
            catch (Exception) { }
        }

        public void Dispose() { }
    }
}
