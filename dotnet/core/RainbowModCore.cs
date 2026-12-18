using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using System.Threading;
using RainbowAnalyticsSDK;
using RainbowAnalyticsSDK.Core;
using RainbowAnalyticsSDK.Internal;

namespace RainbowAnalytics.Mods
{
    /// <summary>
    /// The shared library mod's engine room: one per game install, whatever loader. A loader adapter
    /// calls <see cref="Start"/> once and feeds it the errors the loader sees; mods register through
    /// <see cref="RainbowMod"/>. Owns the one notice/consent state, the install id, the mod list and
    /// error attribution. Sends from its own background thread and never blocks the game's.
    /// </summary>
    public static class RainbowModCore
    {
        internal const string NoticeKey = "notice_shown_for";
        internal const string AskKey = "ask_answer";
        /// <summary>The notice waits this long after start, so it names every mod that registers while the game loads.</summary>
        internal static double NoticeDelaySeconds = 5;
        private const int MaxWaitingReports = 20;

        private static readonly object Lock = new object();          // core state
        private static readonly object CoreThreadLock = new object(); // client lifecycle: Start, Tick, Quit
        private static readonly List<RainbowMod> Pending = new List<RainbowMod>();
        private static readonly List<ModSession> Sessions = new List<ModSession>();
        private static readonly List<PendingReport> Waiting = new List<PendingReport>();
        private static IRainbowModHost _host;
        private static FileStore _store;
        private static GameThreadQueue _work;
        private static ModLog _log = new ModLog(null);
        private static Thread _thread;
        private static volatile bool _running;
        private static volatile bool _quitting;
        private static bool _asking, _askYesThisRun, _askNoThisRun;
        private static readonly Stopwatch SinceStart = new Stopwatch();

        /// <summary>Overrides how often the core thread ticks (tests).</summary>
        internal static int TickMs = 250;

        /// <summary>True once an adapter started the core.</summary>
        public static bool Started => _host != null;

        /// <summary>The mods registered so far, by name (for adapters' notices and menus).</summary>
        public static IList<string> RegisteredMods
        {
            get { lock (Lock) return Sessions.Select(s => s.Name).ToList(); }
        }

        internal static ModContext Context { get; private set; }

        // ─── Starting ─────────────────────────────────────────────

        /// <summary>Starts the core with the loader's details. Call once, from the shared library mod, before other mods load.</summary>
        public static void Start(IRainbowModHost host)
        {
            if (host == null) throw new ArgumentNullException(nameof(host));
            List<RainbowMod> waiting;
            lock (Lock)
            {
                if (_host != null) { _log.Warning("[Rainbow Analytics] Started twice; ignoring the second start."); return; }
                _host = host;
                _log = new ModLog(host);
                RainbowAnalyticsInfo.Stack = string.IsNullOrEmpty(host.StackKey) ? "mods" : host.StackKey;
                _store = new FileStore(host.DataFolder);
                _work = new GameThreadQueue();
                _quitting = false;
                waiting = Pending.ToList();
                Pending.Clear();
            }
            RefreshContext();
            try
            {
                AppDomain.CurrentDomain.UnhandledException += OnUnhandledException;
                AppDomain.CurrentDomain.ProcessExit += OnProcessExit;
            }
            catch (Exception e) { _log.Warning("[Rainbow Analytics] Couldn't watch for unhandled exceptions: " + e.Message); }

            SinceStart.Restart();
            _running = true;
            _thread = new Thread(Run) { IsBackground = true, Name = "Rainbow Analytics" };
            _thread.Start();
            _log.Info("[Rainbow Analytics] " + RainbowAnalyticsInfo.SdkVersion + " ready for " + host.HostGame +
                      (host.IsDevelopment ? " (development data)" : ""));
            foreach (var handle in waiting) Activate(handle);
        }

        /// <summary>The loader's mod for an object a mod passed in, or null (also before Start).</summary>
        internal static LoadedMod TryModFor(object mod)
        {
            var host = _host;
            if (host == null || mod == null) return null;
            try { return host.ModFor(mod); }
            catch (Exception) { return null; }
        }

        internal static void Add(RainbowMod handle)
        {
            lock (Lock)
            {
                if (_host == null) { Pending.Add(handle); return; }
            }
            Activate(handle);
        }

        private static void Activate(RainbowMod handle)
        {
            ModSession session;
            try { session = ModSession.Create(handle, _host, _store, _work, _log); }
            catch (Exception e) { _log.Warning("[Rainbow Analytics] Couldn't start for a mod: " + e); return; }
            if (session == null) return;
            handle.Session = session;
            RainbowMod.Index(handle, session.Mod.Assemblies);
            lock (Lock) Sessions.Add(session);
            // A mod that registered isn't always in the list the loader had at start (late loads)
            if (!Context.Has(handle.ModId)) ModListChanged();
            if (Allowed(usage: false)) WithCore(session.EnsureStarted);
            _log.Info("[Rainbow Analytics] Registered " + session.Name + " " + handle.Version + ".");
        }

        // ─── What the player allows ───────────────────────────────

        /// <summary>
        /// Whether anything may be sent: error reports and sessions (usage false), or the mods' own
        /// events too (usage true). Read from the loader's config every time.
        /// </summary>
        internal static bool Allowed(bool usage)
        {
            var host = _host;
            if (host == null || _quitting) return false;
            RainbowModSettings settings;
            try { settings = host.Settings ?? new RainbowModSettings(); }
            catch (Exception) { return false; }
            if (!settings.CrashReports) return false;
            if (usage && !settings.UsageEvents) return false;
            if (settings.Mode == RainbowConsentMode.Notice) return true;
            // Ask mode: nothing until the player says yes; usage only after "always"
            if (AskedAlways) return true;
            lock (Lock) return !usage && _askYesThisRun;
        }

        private static bool AskedAlways => _store != null && _store.GetString(AskKey) == "always";

        // ─── Errors from the loader ───────────────────────────────

        /// <summary>
        /// An exception the loader caught (a mod's callback threw, an unhandled exception). Sent to every
        /// registered mod whose code is in it; dropped when it touches none.
        /// </summary>
        public static void ReportException(Exception exception, string source = null, bool fatal = false)
        {
            if (exception == null || _host == null) return;
            try
            {
                var matches = Attribution.Find(Snapshot(), exception, null, source);
                if (matches.Count > 0) Deliver(matches, Attribution.SafeToString(exception), fatal ? RAErrorSeverity.Critical : RAErrorSeverity.Error);
            }
            catch (Exception e) { Warn("Couldn't report an exception: " + e.Message); }
        }

        /// <summary>
        /// An error line from a log (Unity's log, the loader's log): its message and stack trace as text.
        /// Sent to every registered mod whose code is in the stack, or whose log source it came from.
        /// </summary>
        public static void ReportLog(string message, string stackTrace, string source = null)
        {
            if (string.IsNullOrEmpty(message) || _host == null) return;
            try
            {
                // Our own lines never count, or a send failure could report itself
                if (message.IndexOf("[Rainbow Analytics]", StringComparison.Ordinal) >= 0 ||
                    message.IndexOf("[RainbowAnalytics]", StringComparison.Ordinal) >= 0) return;
                string text = string.IsNullOrEmpty(stackTrace) ? message : message.TrimEnd() + "\n" + stackTrace;
                var matches = Attribution.Find(Snapshot(), null, text, source);
                if (matches.Count > 0) Deliver(matches, text, RAErrorSeverity.Error);
            }
            catch (Exception e) { Warn("Couldn't report a log error: " + e.Message); }
        }

        internal static void Deliver(List<Attribution.Match> matches, string text, RAErrorSeverity severity)
        {
            var host = _host;
            if (host == null || _quitting) return;
            RainbowModSettings settings;
            try { settings = host.Settings ?? new RainbowModSettings(); } catch (Exception) { return; }
            if (!settings.CrashReports) return;
            text = Scrub.Text(text);

            if (settings.Mode == RainbowConsentMode.Notice || AskedAlways)
            {
                WithCore(() => { foreach (var match in matches) match.Session.SendError(text, severity, match.Via); });
                return;
            }

            RainbowAskRequest request = null;
            lock (Lock)
            {
                if (_askNoThisRun) return;
                if (_askYesThisRun)
                {
                    request = null;
                }
                else
                {
                    if (Waiting.Count < MaxWaitingReports) Waiting.Add(new PendingReport { Matches = matches, Text = text, Severity = severity });
                    if (_asking) return;
                    _asking = true;
                    request = AskRequest(matches, text);
                }
            }
            if (request == null)
            {
                WithCore(() => { foreach (var match in matches) match.Session.SendError(text, severity, match.Via); });
                return;
            }
            try { host.AskToSend(request, answer => _work?.Post(() => Answered(answer))); }
            catch (Exception e)
            {
                Warn("Couldn't ask the player: " + e.Message);
                Answered(RainbowAskAnswer.No);
            }
        }

        private static void Answered(RainbowAskAnswer answer)
        {
            List<PendingReport> reports;
            lock (Lock)
            {
                _asking = false;
                reports = Waiting.ToList();
                Waiting.Clear();
                if (answer == RainbowAskAnswer.No) { _askNoThisRun = true; return; }
                _askYesThisRun = true;
            }
            if (answer == RainbowAskAnswer.Always)
            {
                _store.SetString(AskKey, "always");
                _store.Save();
            }
            WithCore(() =>
            {
                foreach (var report in reports)
                    foreach (var match in report.Matches) match.Session.SendError(report.Text, report.Severity, match.Via);
            });
        }

        private static RainbowAskRequest AskRequest(List<Attribution.Match> matches, string text)
        {
            var names = matches.Select(m => m.Session.Name).Distinct().ToList();
            string summary = (text ?? "").Split('\n')[0].Trim();
            if (summary.Length > 200) summary = summary.Substring(0, 200) + "...";
            string who = names.Count == 1 ? names[0] : string.Join(", ", names.Take(names.Count - 1).ToArray()) + " and " + names.Last();
            return new RainbowAskRequest
            {
                ModNames = names,
                Summary = summary,
                Question = "Send this error report to the author" + (names.Count == 1 ? "" : "s") + " of " + who + "?",
                Details = WhatIsSent,
            };
        }

        // ─── The notice ───────────────────────────────────────────

        internal const string WhatIsSent =
            "A report has the error and its stack trace, the game, loader and mod versions, your list of mods, " +
            "your operating system and a random install id. No names, Steam ids, IP-based location or save files.";

        private static void ShowNoticeIfDue()
        {
            var host = _host;
            if (host == null || SinceStart.Elapsed.TotalSeconds < NoticeDelaySeconds) return;
            RainbowModSettings settings;
            try { settings = host.Settings ?? new RainbowModSettings(); } catch (Exception) { return; }
            if (settings.Mode != RainbowConsentMode.Notice || !settings.CrashReports) return;

            List<ModSession> sessions = Snapshot();
            if (sessions.Count == 0) return;
            var noticed = new HashSet<string>((_store.GetString(NoticeKey) ?? "").Split('\n').Where(s => s.Length > 0));
            var unseen = sessions.Where(s => !noticed.Contains(s.Handle.ModId ?? "")).ToList();
            if (unseen.Count == 0) return;

            string names = string.Join(", ", unseen.Select(s => s.Name).ToArray());
            string text = names + (unseen.Count == 1 ? " sends" : " send") +
                          " error reports" + (settings.UsageEvents ? " and anonymous usage events" : "") +
                          " to " + (unseen.Count == 1 ? "its author" : "their authors") + " through Rainbow Analytics (rainbowanalytics.gg). " +
                          WhatIsSent;
            foreach (var session in unseen) noticed.Add(session.Handle.ModId ?? "");
            _store.SetString(NoticeKey, string.Join("\n", noticed.ToArray()));
            _store.Save();
            try { host.ShowNotice("Rainbow Analytics", text); }
            catch (Exception e) { Warn("Couldn't show the notice: " + e.Message); }
        }

        // ─── The mod list ─────────────────────────────────────────

        /// <summary>The loader's mod list changed (a mod loaded late): the next event of each mod carries the new list.</summary>
        public static void ModListChanged() => RefreshContext();

        private static void RefreshContext()
        {
            var host = _host;
            if (host == null) return;
            IReadOnlyList<LoadedMod> mods;
            try { mods = host.LoadedMods() ?? new List<LoadedMod>(); }
            catch (Exception e) { Warn("Couldn't read the mod list: " + e.Message); mods = new List<LoadedMod>(); }
            var list = mods.Where(m => m != null && !string.IsNullOrEmpty(m.Id))
                           .Select(m => new KeyValuePair<string, string>(Truncate(m.Id, 128), Truncate(string.IsNullOrEmpty(m.Version) ? "0.0.0" : m.Version, 64)))
                           .ToList();
            // Mods that registered without being in the loader's list
            foreach (var session in Snapshot())
                if (!string.IsNullOrEmpty(session.Handle.ModId) && !list.Any(p => string.Equals(p.Key, session.Handle.ModId, StringComparison.OrdinalIgnoreCase)))
                    list.Add(new KeyValuePair<string, string>(Truncate(session.Handle.ModId, 128), Truncate(session.Handle.Version ?? "0.0.0", 64)));
            var old = Context;
            Context = new ModContext
            {
                HostGame = Truncate(host.HostGame, 64),
                HostGameVersion = Truncate(host.HostGameVersion, 64),
                Loader = Truncate(host.Loader, 64),
                LoaderVersion = Truncate(host.LoaderVersion, 64),
                ModpackHash = ModpackHash(list),
                Mods = list.Take(500).Select(p => (object)new Dictionary<string, object> { ["id"] = p.Key, ["version"] = p.Value }).ToList(),
                Ids = new HashSet<string>(list.Select(p => p.Key), StringComparer.OrdinalIgnoreCase),
                Version = (old?.Version ?? 0) + 1,
            };
        }

        /// <summary>
        /// First 16 hex chars of SHA-256 over the sorted, de-duplicated "lowercase id@version" lines
        /// joined by "\n" (the server's contract; [{B,2},{a,1.0}] gives a754b323def5d248).
        /// </summary>
        internal static string ModpackHash(IEnumerable<KeyValuePair<string, string>> mods)
        {
            var lines = mods.Select(m => (m.Key ?? "").ToLowerInvariant() + "@" + (m.Value ?? ""))
                            .Distinct(StringComparer.Ordinal).OrderBy(l => l, StringComparer.Ordinal).ToArray();
            if (lines.Length == 0) return null;
            using (var sha = SHA256.Create())
            {
                byte[] hash = sha.ComputeHash(Encoding.UTF8.GetBytes(string.Join("\n", lines)));
                var hex = new StringBuilder(16);
                for (int i = 0; i < 8; i++) hex.Append(hash[i].ToString("x2"));
                return hex.ToString();
            }
        }

        // ─── The core thread ──────────────────────────────────────

        private static void Run()
        {
            var clock = Stopwatch.StartNew();
            double last = 0;
            while (_running)
            {
                try
                {
                    Thread.Sleep(TickMs);
                    double now = clock.Elapsed.TotalSeconds;
                    float delta = (float)(now - last);
                    last = now;
                    TickOnce(delta);
                }
                catch (ThreadAbortException) { return; }
                catch (Exception e) { Warn("Tick failed: " + e.Message); }
            }
        }

        internal static void TickOnce(float delta)
        {
            if (_quitting) return;
            _work?.Drain();
            ShowNoticeIfDue();
            bool allowed = Allowed(usage: false);
            DateTime now = DateTime.UtcNow;
            lock (CoreThreadLock)
            {
                foreach (var session in Snapshot())
                {
                    if (allowed && !session.Started) session.EnsureStarted();
                    session.ApplySwitches(allowed, now);
                    if (session.Started) session.Client.Tick(delta);
                }
            }
        }

        internal static void WithCore(Action action)
        {
            lock (CoreThreadLock)
            {
                try { action(); }
                catch (Exception e) { Warn(e.ToString()); }
            }
        }

        // ─── Quitting ─────────────────────────────────────────────

        /// <summary>The game is quitting: ends every mod's session and gives the last events up to 2 seconds in all. Safe to call twice.</summary>
        public static void Quit()
        {
            if (_host == null || _quitting) return;
            _quitting = true;
            _running = false;
            try { if (_thread != null && _thread != Thread.CurrentThread) _thread.Join(300); } catch (Exception) { }
            _work?.Drain();
            List<ModSession> started = Snapshot().Where(s => s.Started).ToList();
            if (started.Count == 0) return;
            // In parallel: each mod has its own endpoint key, and the game is waiting on us
            var threads = started.Select(session => new Thread(() =>
            {
                lock (session) { try { session.Client.OnQuit(); } catch (Exception) { } }
            }) { IsBackground = true }).ToList();
            foreach (var thread in threads) thread.Start();
            var deadline = Stopwatch.StartNew();
            foreach (var thread in threads)
            {
                int left = 2500 - (int)deadline.ElapsedMilliseconds;
                if (left <= 0 || !thread.Join(left)) break;
            }
        }

        private static void OnProcessExit(object sender, EventArgs e) => Quit();

        private static void OnUnhandledException(object sender, UnhandledExceptionEventArgs e)
        {
            if (e.ExceptionObject is Exception exception)
            {
                ReportException(exception, null, fatal: e.IsTerminating);
                // The process is going down: send what we have now
                if (e.IsTerminating) Quit();
            }
        }

        // ─── Helpers ──────────────────────────────────────────────

        private static List<ModSession> Snapshot()
        {
            lock (Lock) return Sessions.ToList();
        }

        internal static void Warn(string message) => _log.Warning("[Rainbow Analytics] " + message);

        private static string Truncate(string value, int max) =>
            string.IsNullOrEmpty(value) ? (value ?? "") : (value.Length <= max ? value : value.Substring(0, max));

        /// <summary>Sends every mod's queue now and applies the answers (tests only).</summary>
        internal static void FlushForTests()
        {
            TickOnce(0);
            WithCore(() => { foreach (var session in Snapshot()) if (session.Started) session.Client.Flush(); });
        }

        /// <summary>Applies answers the network handed back (tests only).</summary>
        internal static void DrainForTests() => _work?.Drain();

        /// <summary>
        /// Ends every session (as <see cref="Quit"/>), stops the core thread, lets go of every
        /// AppDomain handler and forgets all state, so the core's assembly can unload (tModLoader's
        /// Mods > Reload) and a later <see cref="Start"/> begins fresh. Mods must register again after it.
        /// </summary>
        public static void Shutdown()
        {
            Quit();
            ResetState();
        }

        /// <summary>Forgets everything without sending (tests).</summary>
        internal static void ResetForTests() => ResetState();

        private static void ResetState()
        {
            _running = false;
            try { if (_thread != null && _thread != Thread.CurrentThread) _thread.Join(2000); } catch (Exception) { }
            _thread = null;
            try
            {
                AppDomain.CurrentDomain.UnhandledException -= OnUnhandledException;
                AppDomain.CurrentDomain.ProcessExit -= OnProcessExit;
            }
            catch (Exception) { }
            List<RainbowMod> handles;
            lock (Lock)
            {
                handles = Sessions.Select(s => s.Handle).ToList();
                Pending.Clear();
                Sessions.Clear();
                Waiting.Clear();
                _host = null;
                _store = null;
                _work = null;
                _asking = _askYesThisRun = _askNoThisRun = false;
                _quitting = false;
                Context = null;
                _log = new ModLog(null);
            }
            foreach (var handle in handles) handle.Session = null;
            RainbowMod.ForgetAll();
            Attribution.Types.Clear();
            HarmonyBridge.Clear();
        }

        private sealed class PendingReport
        {
            public List<Attribution.Match> Matches;
            public string Text;
            public RAErrorSeverity Severity;
        }
    }

    /// <summary>What every event says about the game, the loader and the mod list.</summary>
    internal sealed class ModContext
    {
        public string HostGame, HostGameVersion, Loader, LoaderVersion, ModpackHash;
        public List<object> Mods;
        public HashSet<string> Ids;
        public int Version;

        public bool Has(string id) => !string.IsNullOrEmpty(id) && Ids != null && Ids.Contains(id);
    }

    /// <summary>The client core's log, into the loader's log.</summary>
    internal sealed class ModLog : ILog
    {
        private readonly IRainbowModHost _host;
        public ModLog(IRainbowModHost host) { _host = host; }

        public void Info(string message) => Write(RainbowLogLevel.Info, message);
        public void Verbose(string message) { }
        public void Warning(string message) => Write(RainbowLogLevel.Warning, message);

        private void Write(RainbowLogLevel level, string message)
        {
            try
            {
                if (_host != null) _host.Log(level, message);
                else Console.WriteLine(message);
            }
            catch (Exception) { }
        }
    }
}
