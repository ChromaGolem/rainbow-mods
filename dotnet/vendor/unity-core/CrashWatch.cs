using System;
using System.Collections.Generic;
using System.IO;
using System.Threading;

namespace RainbowAnalyticsSDK.Core
{
    /// <summary>
    /// What the next launch needs to tell how the last session died. A crash in engine, plugin or
    /// driver code kills the process before C# can send anything, so the client keeps a marker of
    /// the running session (in the store, with the open session) and this class keeps two small
    /// files next to it:
    ///
    /// - the breadcrumbs as they stood at the last save, so the crash report shows the log lines,
    ///   scene loads and notes from before it, and
    /// - a freeze note, written by a watchdog thread while the main thread has stopped answering,
    ///   so a game that froze and was then closed reads as a freeze rather than a crash.
    ///
    /// Not used on WebGL (browsers close tabs without telling the game, and there are no threads)
    /// or in the editor.
    /// </summary>
    internal sealed class CrashWatch
    {
        /// <summary>The main thread counts as frozen after this long without a frame.</summary>
        public const double FreezeSeconds = 5;
        /// <summary>How often the watchdog looks.</summary>
        public const int CheckIntervalMs = 1000;

        internal const string FreezeFileName = "rainbow-analytics-freeze.json";
        internal const string BreadcrumbsFileName = "rainbow-analytics-crash-breadcrumbs.json";

        private readonly string _freezePath;
        private readonly string _breadcrumbsPath;
        private readonly object _fileLock = new object();
        private long _lastBeatMs;          // written on the main thread, read by the watchdog
        private int _suspended;            // 1 while paused or unfocused: no frames is expected then
        private long _frozenSinceMs;       // the watchdog's own state
        private Thread _thread;
        private volatile bool _running;

        internal Func<DateTime> UtcNow = () => DateTime.UtcNow;
        /// <summary>The breadcrumbs to save when a freeze starts (they are not saved every frame).</summary>
        internal Func<List<object>> Breadcrumbs;

        public CrashWatch(string directory)
        {
            _freezePath = Path.Combine(directory, FreezeFileName);
            _breadcrumbsPath = Path.Combine(directory, BreadcrumbsFileName);
        }

        /// <summary>What the files said about the previous launch. Read once, then the files are cleared.</summary>
        internal sealed class Leftovers
        {
            /// <summary>Unix milliseconds when the main thread last answered before a freeze that never ended, or 0.</summary>
            public long FrozenSinceMs;
            /// <summary>Unix milliseconds when the watchdog last saw that freeze still going, or 0.</summary>
            public long FrozenAtMs;
            /// <summary>Breadcrumbs saved at <see cref="BreadcrumbsSavedMs"/>, each timed in ago_ms before then.</summary>
            public List<object> Breadcrumbs;
            public long BreadcrumbsSavedMs;

            public bool Froze => FrozenSinceMs > 0 && FrozenAtMs >= FrozenSinceMs;
        }

        // ─── Main thread ───────────────────────────────────────────

        /// <summary>Starts the watchdog thread. Safe to call twice.</summary>
        public void Start()
        {
            Beat();
            if (_running) return;
            _running = true;
            _thread = new Thread(Run) { IsBackground = true, Name = "Rainbow Analytics freeze watch" };
            _thread.Start();
        }

        public void Stop()
        {
            _running = false;
            ClearFreeze();
        }

        /// <summary>Every frame: the main thread is alive.</summary>
        public void Beat() => Interlocked.Exchange(ref _lastBeatMs, NowMs());

        /// <summary>
        /// While the game is paused, in the background or unfocused (desktop games that stop
        /// rendering then), frames stop on purpose and don't count as a freeze.
        /// </summary>
        public void Suspend(bool suspended)
        {
            Interlocked.Exchange(ref _suspended, suspended ? 1 : 0);
            if (!suspended) Beat();
        }

        /// <summary>Saves the breadcrumbs as they stand now. Null or empty clears the file.</summary>
        public void SaveBreadcrumbs(List<object> crumbs)
        {
            lock (_fileLock)
            {
                if (crumbs == null || crumbs.Count == 0) { Delete(_breadcrumbsPath); return; }
                Write(_breadcrumbsPath, Json.Write(new Dictionary<string, object> { ["saved_ms"] = NowMs(), ["crumbs"] = crumbs }));
            }
        }

        /// <summary>Reads what the previous launch left and clears it, so it is reported once.</summary>
        public Leftovers TakeLeftovers()
        {
            var left = new Leftovers();
            lock (_fileLock)
            {
                if (Json.Read(ReadFile(_freezePath)) is Dictionary<string, object> freeze)
                {
                    left.FrozenSinceMs = Long(freeze, "since_ms");
                    left.FrozenAtMs = Long(freeze, "at_ms");
                }
                if (Json.Read(ReadFile(_breadcrumbsPath)) is Dictionary<string, object> saved && saved.TryGetValue("crumbs", out object list) && list is List<object> crumbs)
                {
                    left.Breadcrumbs = crumbs;
                    left.BreadcrumbsSavedMs = Long(saved, "saved_ms");
                }
                Delete(_freezePath);
                Delete(_breadcrumbsPath);
            }
            return left;
        }

        // ─── Watchdog ──────────────────────────────────────────────

        private void Run()
        {
            while (_running)
            {
                try { Thread.Sleep(CheckIntervalMs); Check(); }
                catch (ThreadAbortException) { return; }
                catch (Exception) { /* never take the game down over a crash report */ }
            }
        }

        /// <summary>One look at the main thread. The watchdog calls it every second; tests call it directly.</summary>
        internal void Check()
        {
            long now = NowMs();
            long lastBeat = Interlocked.Read(ref _lastBeatMs);
            bool stalled = Interlocked.CompareExchange(ref _suspended, 0, 0) == 0 && lastBeat > 0 && now - lastBeat >= FreezeSeconds * 1000;

            if (!stalled)
            {
                if (_frozenSinceMs != 0) ClearFreeze();
                return;
            }

            bool started = _frozenSinceMs != lastBeat;
            _frozenSinceMs = lastBeat;
            lock (_fileLock)
            {
                Write(_freezePath, Json.Write(new Dictionary<string, object> { ["since_ms"] = lastBeat, ["at_ms"] = now }));
            }
            // The log lines just before a freeze are the useful ones: save them once as it starts
            if (started) SaveBreadcrumbs(Breadcrumbs?.Invoke());
        }

        private void ClearFreeze()
        {
            _frozenSinceMs = 0;
            lock (_fileLock) Delete(_freezePath);
        }

        // ─── Files ─────────────────────────────────────────────────

        private long NowMs() => new DateTimeOffset(DateTime.SpecifyKind(UtcNow(), DateTimeKind.Utc)).ToUnixTimeMilliseconds();

        private static long Long(Dictionary<string, object> values, string key) =>
            values.TryGetValue(key, out object value) && value is long number ? number : value is double d ? (long)d : 0;

        private static string ReadFile(string path)
        {
            try { return File.Exists(path) ? File.ReadAllText(path) : null; }
            catch (Exception) { return null; }
        }

        private static void Write(string path, string text)
        {
            try
            {
                string temp = path + ".tmp";
                File.WriteAllText(temp, text);
                if (File.Exists(path)) File.Delete(path);
                File.Move(temp, path);
            }
            catch (Exception) { /* a full or read-only disk only costs the crash report its details */ }
        }

        private static void Delete(string path)
        {
            try { if (File.Exists(path)) File.Delete(path); }
            catch (Exception) { }
        }
    }
}
