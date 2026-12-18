using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;

namespace RainbowAnalyticsSDK.Core
{
    /// <summary>
    /// Everything the SDK does, minus Unity: sessions, the event queue, batching and retries,
    /// signing, remote configs and A/B test tagging. Speaks GameAnalytics' Collection API, which
    /// Rainbow accepts unchanged (POST /v2/{game_key}/events, POST /remote_configs/v1/init,
    /// Authorization = base64(HMAC-SHA256(body, secret key))).
    ///
    /// Public members are called on the main thread, except the Track* methods, which may be
    /// called from any thread (Unity's threaded log callback reports errors).
    /// </summary>
    internal sealed class RainbowClient
    {
        // Same limits as the GameAnalytics SDK
        public const float FlushIntervalSeconds = 8f;
        public const int MaxBatchSize = 500;
        public const int MaxQueuedEvents = 5000;
        public const int MaxMessageLength = 8192;
        public const double NewSessionAfterPauseSeconds = 20;
        public const int MaxCustomFields = 50;
        public const int MaxCustomFieldString = 256;
        // An event kind (category and event id) sent more often than this in one minute is almost
        // always a call made every frame. Extra repeats are dropped here, like Rainbow's collector
        // does, and a summary event tells the dashboard how many.
        public const int MaxRepeatsPerMinute = 1000;
        /// <summary>A health event (frame rate, memory, loads) goes out this often during play, and when a session ends.</summary>
        public const float HealthIntervalSeconds = 300f;
        internal const string RepeatsDroppedEvent = "rainbow_repeats_dropped";

        // Store keys. The user id and session count keys match the RainbowAnalyticsBackend that
        // Alchemy Survivors shipped before this package, so its players keep their ids.
        internal const string UserIdKey = "rainbow_analytics.user_id";
        internal const string SessionNumKey = "rainbow_analytics.session_num";
        internal const string TransactionNumKey = "rainbow_analytics.transaction_num";
        private static readonly string[] DimensionKeys = { "custom_01", "custom_02", "custom_03" };
        internal const string RecentPurchasesKey = "rainbow_analytics.recent_purchases";
        /// <summary>How many transaction ids are remembered to keep a redelivered purchase from counting twice.</summary>
        internal const int MaxRecentPurchases = 50;
        /// <summary>The named event that carries ad revenue.</summary>
        public const string AdRevenueEvent = "ad_revenue";
        internal const string SdkConfigKey = "rainbow_analytics.sdk_config";
        internal const string OpenSessionKey = "rainbow_analytics.open_session";
        internal const string PendingKey = "rainbow_analytics.pending";

        // Where the queue is kept in the store instead of a file (WebGL), only the newest events
        // are kept: browsers cap local storage
        public const int MaxStoredPendingEvents = 300;
        // The open session's last-seen time is saved every few sends (about 30 seconds)
        private const int TicksPerHeartbeatSave = 4;

        private static readonly Regex CustomFieldKey = new Regex("^[A-Za-z0-9_]{1,64}$");
        private static readonly Regex EventName = new Regex("^[a-z][a-z0-9_]{0,63}$");
        public const int MaxListItems = 50;
        public const string RunScope = "run";

        private readonly ClientOptions _options;
        private readonly DeviceInfo _device;
        private readonly ITransport _transport;
        private readonly IStore _store;
        private readonly ILog _log;

        private readonly object _lock = new object();
        private readonly object _fileLock = new object();              // one writer of the pending file at a time
        private readonly Queue<Action> _mainThread = new Queue<Action>();   // work handed back by background jobs

        /// <summary>
        /// Runs a job off the main thread (a thread pool in Unity). When set, building and signing
        /// each batch and the periodic save of unsent events happen there, and only the hand-over to
        /// the network stays on the main thread. Null (browser builds, tests) does everything inline.
        /// </summary>
        internal Action<Action> Background;

        /// <summary>Whether verbose logging is on; when it isn't, the log lines are never even built. Null means on.</summary>
        internal Func<bool> VerboseEnabled;

        private bool Verbose => VerboseEnabled == null || VerboseEnabled();
        private readonly List<string> _queue = new List<string>();
        private readonly HashSet<string> _errorMessages = new HashSet<string>();
        private readonly string[] _dimensions = new string[3];
        private Dictionary<string, object> _globalFields = new Dictionary<string, object>();
        // Context copied onto every event while open (the run's character, realm...), in the
        // order the scopes were opened; later scopes win on a clash
        private readonly List<KeyValuePair<string, Dictionary<string, object>>> _scopes = new List<KeyValuePair<string, Dictionary<string, object>>>();
        private DateTime? _runStartedUtc;

        private string _userId;
        private string _sessionId;
        private int _sessionNum;
        private DateTime _sessionStartUtc;
        private DateTime? _pausedAtUtc;
        private long _serverOffsetSeconds;
        private bool _flushing;
        private int _inFlight;   // events at the front of the queue that a send is carrying
        private float _sinceFlush;
        private int _ticks;
        private bool _warnedUnauthorized;
        // What a crash report needs to say about the running session
        private string _scene;
        private bool _inBackground;
        private DateTime? _lowMemoryUtc;
        private float _sinceHealth;
        private long _repeatMinute = -1;
        private readonly Dictionary<string, int> _repeats = new Dictionary<string, int>();
        private readonly HashSet<string> _warnedRepeats = new HashSet<string>();

        // Remote configs and A/B test, from the last init response (or the cached copy of it)
        private List<RemoteConfig> _configs = new List<RemoteConfig>();
        private string _abId = "";
        private string _abVariantId = "";

        internal Func<DateTime> UtcNow = () => DateTime.UtcNow;
        /// <summary>The editor's Event Viewer, when one is listening.</summary>
        internal IClientObserver Observer;

        /// <summary>
        /// Adds fields to every event just before it is queued (the mod libraries add the host game,
        /// loader and mod list). Called with the event's category and the event. Never set by the engine SDKs.
        /// </summary>
        internal Action<string, Dictionary<string, object>> Annotate;

        /// <summary>Log lines, scene loads and notes sent with each error event. Null sends none.</summary>
        internal BreadcrumbTrail Breadcrumbs = new BreadcrumbTrail();
        /// <summary>Frame rate, memory and load times between health events.</summary>
        internal readonly PerformanceSampler Performance = new PerformanceSampler();
        /// <summary>
        /// Breadcrumb and freeze files for crash reports, when <see cref="ClientOptions.DetectCrashes"/>
        /// is on and the platform has a writable folder. Null keeps crash reports to what the store holds.
        /// </summary>
        internal CrashWatch Crashes;
        /// <summary>Send the device's model, CPU, GPU, memory and resolution with health events (GA's "health hardware info").</summary>
        public bool TrackHardware { get; set; } = true;
        /// <summary>The screen resolution ("1920x1080") when a health event is sent; null leaves it out.</summary>
        internal Func<string> Resolution;
        internal volatile string ConnectionType = "offline";
        /// <summary>The Steam app id the Steam client launched (a demo has its own), sent with every event so Rainbow can pick the edition.</summary>
        internal volatile string SteamAppId;
        /// <summary>The edition the game names outright ("steam-demo"), sent with every event. Wins over the game's edition rules.</summary>
        internal volatile string Edition;

        public RainbowClient(ClientOptions options, DeviceInfo device, ITransport transport, IStore store, ILog log)
        {
            _options = options;
            _device = device;
            _transport = transport;
            _store = store;
            _log = log;
        }

        public bool SubmissionEnabled { get; private set; } = true;
        public bool CacheWhileDisabled { get; private set; }
        public bool SessionActive { get; private set; }
        public bool RemoteConfigsReady { get; private set; }
        public string UserId => _userId;
        public string SessionId => _sessionId;
        public int SessionNum => _sessionNum;
        public string AbId => _abId;
        public string AbVariantId => _abVariantId;
        public string CustomUserId { get; set; }
        public string BuildOverride { get; set; }

        /// <summary>Raised on the main thread when remote configs arrive from the server (or the cache, when offline).</summary>
        public event Action RemoteConfigsUpdated;

        /// <summary>Raised after an error event is queued, on the thread that reported it (see <see cref="RAErrorReport"/>).</summary>
        public event Action<RAErrorReport> ErrorTracked;

        /// <summary>Whether the game takes screenshots with errors, from the last init answer; null until it arrives.</summary>
        public bool? AttachmentsEnabled { get; internal set; }

        internal ITransport Transport => _transport;
        internal string CurrentBuild => Build;
        internal string Platform => _device.Platform;
        internal string AttachmentsUrl => Host + "/v2/" + Uri.EscapeDataString(_options.GameKey ?? "") + "/attachments";
        internal string CrashReportsUrl => Host + "/v2/" + Uri.EscapeDataString(_options.GameKey ?? "") + "/crash_reports";

        /// <summary>Whether the game takes the platform's crash files, from the last init answer; null until it arrives.</summary>
        public bool? CrashReportsEnabled { get; internal set; }

        /// <summary>Where the platform keeps its record of the last crash (set by the Unity layer before Start); null on platforms without one.</summary>
        internal IPlatformCrashes PlatformCrashes;
        /// <summary>Sends the platform's crash files beside a crash found on the next launch; null leaves them unsent.</summary>
        internal CrashReportUploader CrashUploads;

        internal int QueuedCount { get { lock (_lock) return _queue.Count; } }

        private string Build => string.IsNullOrEmpty(BuildOverride) ? _device.Build : BuildOverride;

        // ─── Lifecycle ─────────────────────────────────────────────

        public void Start()
        {
            _userId = !string.IsNullOrEmpty(CustomUserId) ? CustomUserId : _store.GetString(UserIdKey);
            if (string.IsNullOrEmpty(_userId))
            {
                _userId = Guid.NewGuid().ToString();
                _store.SetString(UserIdKey, _userId);
                _store.Save();
            }

            LoadCachedSdkConfig();
            LoadPending();
            RecoverUnfinishedSession();
            if (!_options.ManualSessionHandling) StartSession();
        }

        public void StartSession()
        {
            if (SessionActive) EndSession();

            int.TryParse(_store.GetString(SessionNumKey), NumberStyles.Integer, CultureInfo.InvariantCulture, out int previous);
            _sessionNum = previous + 1;
            _store.SetString(SessionNumKey, _sessionNum.ToString(CultureInfo.InvariantCulture));
            _store.Save();
            _sessionId = Guid.NewGuid().ToString();
            _sessionStartUtc = UtcNow();
            SessionActive = true;
            Performance.ResetSession();
            _sinceHealth = 0;
            _lowMemoryUtc = null;
            lock (_lock) _errorMessages.Clear();
            SaveOpenSession();

            // Configs refresh once per session, like GA. Events in the meantime carry the
            // cached A/B assignment.
            RequestInit();
            Enqueue(NewEvent("user"));
        }

        public void EndSession() => EndSession(UtcNow());

        private void EndSession(DateTime endUtc)
        {
            if (!SessionActive) return;
            SendHealth(true);
            var e = NewEvent("session_end");
            e["length"] = Math.Max(0L, (long)(endUtc - _sessionStartUtc).TotalSeconds);
            Enqueue(e);
            SessionActive = false;
            ClearOpenSession();
            Flush();
        }

        /// <summary>Call every frame with the unscaled delta time; sends a batch every 8 seconds.</summary>
        public void Tick(float unscaledDeltaTime)
        {
            Crashes?.Beat();
            RunMainThreadWork();
            ReportDroppedRepeats();
            if (SessionActive)
            {
                Performance.AddFrame(unscaledDeltaTime);
                _sinceHealth += unscaledDeltaTime;
                if (_sinceHealth >= HealthIntervalSeconds) SendHealth(false);
            }
            _sinceFlush += unscaledDeltaTime;
            if (_sinceFlush < FlushIntervalSeconds) return;
            _sinceFlush = 0;
            if (++_ticks % TicksPerHeartbeatSave == 0) Persist(true);
            Flush(true);
        }

        // What background jobs handed back (a signed batch ready to post). Main thread only.
        private void RunMainThreadWork()
        {
            while (true)
            {
                Action work;
                lock (_mainThread)
                {
                    if (_mainThread.Count == 0) return;
                    work = _mainThread.Dequeue();
                }
                work();
            }
        }

        private void OnMainThread(Action work)
        {
            lock (_mainThread) _mainThread.Enqueue(work);
        }

        /// <summary>
        /// Saves unsent events and the open session's last-seen time. Called on pause, on focus
        /// loss and every ~30 seconds, because browsers (and crashes) never send a quit.
        /// </summary>
        public void Persist() => Persist(false);

        // inBackground: the routine save during play, where writing the file must not cost a frame.
        // Pause, focus loss and quit save inline: the process may not live to finish a background job.
        private void Persist(bool inBackground)
        {
            if (SessionActive) SaveOpenSession();
            var background = Background;
            if (inBackground && background != null && !_options.PendingInStore) background(SavePending);
            else SavePending();
            _store.Save();
            if (SessionActive) Crashes?.SaveBreadcrumbs(Breadcrumbs?.Snapshot());
        }

        /// <summary>The window lost focus (in WebGL: the tab was hidden or closed). Saves and sends what's queued.</summary>
        public void OnFocusLost()
        {
            // Desktop games may stop rendering while unfocused: that isn't a freeze
            Crashes?.Suspend(true);
            Persist();
            Flush();
        }

        public void OnFocusGained() => Crashes?.Suspend(_inBackground);

        /// <summary>A scene finished loading: crash reports name the last one.</summary>
        public void SceneLoaded(string sceneName)
        {
            if (string.IsNullOrEmpty(sceneName)) return;
            _scene = Truncate(sceneName, 128);
            if (_options.DetectCrashes && SessionActive) Persist();
        }

        /// <summary>
        /// The operating system warned that memory is low (Unity's Application.lowMemory). If the
        /// session then ends without a quit, the crash is reported as running out of memory.
        /// </summary>
        public void NoteLowMemory()
        {
            _lowMemoryUtc = UtcNow();
            if (_options.DetectCrashes && SessionActive) Persist();
        }

        public void OnPause(bool paused)
        {
            _inBackground = paused;
            Crashes?.Suspend(paused);
            if (paused)
            {
                _pausedAtUtc = UtcNow();
                // Phones may stop the app while it's in the background: report what's measured so far
                if (SessionActive) SendHealth(false);
                Persist();
                Flush();
            }
            else if (_pausedAtUtc.HasValue)
            {
                // Like GA: a pause longer than 20 seconds (mobile backgrounding) ends the session
                // at the moment of the pause, and resuming starts a new one
                bool longPause = (UtcNow() - _pausedAtUtc.Value).TotalSeconds > NewSessionAfterPauseSeconds;
                DateTime pausedAt = _pausedAtUtc.Value;
                _pausedAtUtc = null;
                if (longPause && SessionActive && !_options.ManualSessionHandling)
                {
                    EndSession(pausedAt);
                    StartSession();
                }
                else if (SessionActive && _options.DetectCrashes)
                {
                    SaveOpenSession();   // back in the foreground
                    _store.Save();
                }
            }
        }

        public void OnQuit()
        {
            Crashes?.Stop();
            if (SessionActive)
            {
                SendHealth(true);
                var e = NewEvent("session_end");
                e["length"] = Math.Max(0L, (long)(UtcNow() - _sessionStartUtc).TotalSeconds);
                Enqueue(e);
                SessionActive = false;
                ClearOpenSession();
            }
            SavePending();
            _store.Save();
            if (!SubmissionEnabled) return;

            // Give the last batch (with session_end) a couple of seconds. Where the platform
            // can't block, the saved file goes out on the next launch instead.
            List<string> batch = TakeBatch();
            if (batch == null) return;
            if (_options.QuitSendTimeoutMs <= 0) return;   // saved above; it goes out on the next launch
            byte[] body = Body(batch);
            if (_transport.TrySendBlocking(EventsUrl, body, Sign(body), _options.QuitSendTimeoutMs, out long code) &&
                IsFinal(code))
            {
                RemoveSent(batch.Count);
                SavePending();
                _store.Save();
            }
        }

        // ─── Sessions that never got a quit ────────────────────────
        // WebGL tabs close without OnApplicationQuit, and crashes skip it everywhere, so the open
        // session's id and last-seen time are saved as it runs. If the next launch finds one,
        // it sends that session's session_end with the length up to when it was last seen,
        // the way GA's native SDKs do.

        private void SaveOpenSession()
        {
            if (string.IsNullOrEmpty(_sessionId)) return;
            var open = new Dictionary<string, object>
            {
                ["id"] = _sessionId,
                ["num"] = _sessionNum,
                ["start"] = ToUnix(_sessionStartUtc),
                ["last"] = ToUnix(UtcNow()),
            };
            if (_options.DetectCrashes)
            {
                // What the next launch needs to report a crash (see CrashReport)
                open["state"] = _inBackground ? "background" : "foreground";
                open["build"] = Build;
                if (_scene != null) open["scene"] = _scene;
                if (_lowMemoryUtc.HasValue) open["low_memory"] = ToUnix(_lowMemoryUtc.Value);
                long memory = Performance.CurrentAppMemoryBytes();
                if (memory > 0) open["memory_mb"] = (long)Math.Round(memory / 1048576d);
            }
            _store.SetString(OpenSessionKey, Json.Write(open));
        }

        private void ClearOpenSession() => _store.SetString(OpenSessionKey, "");

        private void RecoverUnfinishedSession()
        {
            // Read (and clear) the crash files every launch, so nothing stale is reported later
            CrashWatch.Leftovers leftovers = Crashes?.TakeLeftovers();
            if (!(Json.Read(_store.GetString(OpenSessionKey)) is Dictionary<string, object> open)) return;
            ClearOpenSession();
            if (!(open.TryGetValue("id", out object id) && id is string sessionId) || sessionId.Length == 0) return;
            long start = open.TryGetValue("start", out object s) && s is long st ? st : 0;
            long last = open.TryGetValue("last", out object l) && l is long ls ? ls : start;
            int num = open.TryGetValue("num", out object n) && n is long nl ? (int)nl : 0;

            if (_options.DetectCrashes) TrackCrash(open, sessionId, num, start, last, leftovers);

            var e = NewEvent("session_end");
            if (e == null) return;
            e["session_id"] = sessionId;
            e["session_num"] = num;
            e["client_ts"] = last + System.Threading.Interlocked.Read(ref _serverOffsetSeconds);
            e["length"] = Math.Max(0L, last - start);
            Enqueue(e);
        }

        // A session the game never quit, last seen in the foreground, died: report it as a crash
        // (or a freeze, or running out of memory) in that session, at the time it was last seen.
        private void TrackCrash(Dictionary<string, object> open, string sessionId, int num, long start, long last, CrashWatch.Leftovers leftovers)
        {
            var crash = CrashReport.FromOpenSession(open, start, last, leftovers, _device);
            if (crash == null) return;

            // What the platform recorded about the exit: Android knows when the player swiped the
            // game away or the system took its memory, and desktops and phones keep a crash file
            PlatformExit exit = null;
            try { exit = PlatformCrashes?.Find(start, crash.AtSeconds); }
            catch (Exception ex) { _log.Verbose("[RainbowAnalytics] Couldn't read the platform's crash record: " + ex.Message); }
            if (exit != null && exit.NotACrash) return;
            if (exit?.Kind != null) crash.ChangeKind(exit.Kind);
            var e = NewEvent("error");
            if (e == null) return;
            e["session_id"] = sessionId;
            e["session_num"] = num;
            e["client_ts"] = crash.AtSeconds + System.Threading.Interlocked.Read(ref _serverOffsetSeconds);
            if (open.TryGetValue("build", out object build) && build is string b && b.Length > 0) e["build"] = b;
            e["severity"] = "critical";
            e["message"] = crash.Message;
            e["crash"] = crash.Fields;
            if (Breadcrumbs != null && Breadcrumbs.Enabled && crash.Breadcrumbs != null) e["breadcrumbs"] = crash.Breadcrumbs;
            // Not raised as ErrorTracked: a screenshot now would show this launch, not the crash
            Add(e);

            if (exit != null && exit.Files.Count > 0 && _options.SendCrashReports && CrashUploads != null)
                CrashUploads.UploadAll((string)e["event_uuid"], exit.Files, sessionId, e.TryGetValue("build", out object eb) ? eb as string : Build);
        }

        private static long ToUnix(DateTime utc) =>
            new DateTimeOffset(DateTime.SpecifyKind(utc, DateTimeKind.Utc)).ToUnixTimeSeconds();

        /// <summary>Forgets every unsent event, in memory and saved on the device (the player opted out).</summary>
        public void DiscardQueue()
        {
            lock (_lock)
            {
                _queue.Clear();
                _inFlight = 0;
            }
            SavePending();
            _store.Save();
        }

        public void SetSubmission(bool enabled, bool cacheWhileDisabled)
        {
            SubmissionEnabled = enabled;
            CacheWhileDisabled = cacheWhileDisabled;
        }

        // ─── Dimensions and custom fields ──────────────────────────

        public void SetDimension(int slot, string value)
        {
            if (slot < 1 || slot > 3) return;
            lock (_lock) _dimensions[slot - 1] = string.IsNullOrEmpty(value) ? null : Truncate(value, 64);
        }

        public void SetGlobalCustomFields(IDictionary<string, object> fields)
        {
            var clean = CleanFields(fields) ?? new Dictionary<string, object>();
            lock (_lock) _globalFields = clean;
        }

        // ─── Scopes and runs ───────────────────────────────────────

        /// <summary>Opens (or replaces) a named scope whose fields ride on every event until it ends.</summary>
        public void StartScope(string scope, IDictionary<string, object> fields)
        {
            if (string.IsNullOrEmpty(scope)) { Warn("a scope needs a name"); return; }
            var clean = CleanFields(fields, true) ?? new Dictionary<string, object>();
            lock (_lock)
            {
                _scopes.RemoveAll(s => s.Key == scope);
                _scopes.Add(new KeyValuePair<string, Dictionary<string, object>>(scope, clean));
            }
        }

        /// <summary>Changes some fields of an open scope (the realm after travel, say). Starts it if it isn't open.</summary>
        public void UpdateScope(string scope, IDictionary<string, object> fields)
        {
            var clean = CleanFields(fields, true);
            if (clean == null) return;
            lock (_lock)
            {
                int index = _scopes.FindIndex(s => s.Key == scope);
                if (index < 0) { _scopes.Add(new KeyValuePair<string, Dictionary<string, object>>(scope, clean)); return; }
                var merged = new Dictionary<string, object>(_scopes[index].Value);
                foreach (var pair in clean) merged[pair.Key] = pair.Value;
                _scopes[index] = new KeyValuePair<string, Dictionary<string, object>>(scope, merged);
            }
        }

        public void EndScope(string scope)
        {
            lock (_lock) _scopes.RemoveAll(s => s.Key == scope);
        }

        public bool InRun { get { lock (_lock) return _runStartedUtc.HasValue; } }

        public string RunId
        {
            get
            {
                lock (_lock)
                {
                    var run = _scopes.Find(s => s.Key == RunScope).Value;
                    return run != null && run.TryGetValue("run_id", out object id) ? id as string : null;
                }
            }
        }

        /// <summary>
        /// Starts a run: opens the "run" scope with these fields plus a run_id, so every event until
        /// <see cref="EndRun"/> carries them along with run_clock_s, and sends a "run_start" event. Pass
        /// the saved runId to resume a run after Save &amp; Quit. Starting a run while one is open ends
        /// the old one with outcome "abandoned" first.
        /// </summary>
        public string StartRun(IDictionary<string, object> fields, string runId = null, IDictionary<string, object> startProperties = null)
        {
            if (InRun) EndRun(new Dictionary<string, object> { ["outcome"] = "abandoned" });
            var scope = fields == null ? new Dictionary<string, object>() : new Dictionary<string, object>(fields);
            scope["run_id"] = string.IsNullOrEmpty(runId) ? Guid.NewGuid().ToString() : Truncate(runId, MaxCustomFieldString);
            StartScope(RunScope, scope);
            lock (_lock) _runStartedUtc = UtcNow();
            TrackNamed("run_start", startProperties, null);
            return (string)scope["run_id"];
        }

        public void UpdateRun(IDictionary<string, object> fields) => UpdateScope(RunScope, fields);

        /// <summary>
        /// Ends the run: sends "run_end" with these properties (by convention "outcome", plus anything
        /// summarizing the run) and closes the scope. duration_s defaults to the wall-clock time since
        /// <see cref="StartRun"/>; pass your own when the game pauses its run timer.
        /// </summary>
        public void EndRun(IDictionary<string, object> properties)
        {
            if (!InRun) { Warn("EndRun was called without a run in progress"); return; }
            var own = properties == null ? new Dictionary<string, object>() : new Dictionary<string, object>(properties);
            if (!own.ContainsKey("duration_s")) own["duration_s"] = RunClockSeconds() ?? 0;
            TrackNamed("run_end", own, null);
            lock (_lock) _runStartedUtc = null;
            EndScope(RunScope);
        }

        private double? RunClockSeconds()
        {
            lock (_lock)
            {
                if (!_runStartedUtc.HasValue) return null;
                return Math.Round(Math.Max(0, (UtcNow() - _runStartedUtc.Value).TotalSeconds), 1);
            }
        }

        // ─── Player properties ─────────────────────────────────────

        /// <summary>Replaces these player properties (what a player has unlocked, owns or has set).</summary>
        public void SetPlayerProperties(IDictionary<string, object> properties) => TrackPlayer("set", properties);

        /// <summary>Sets these player properties only where the player doesn't have them yet.</summary>
        public void SetPlayerPropertiesOnce(IDictionary<string, object> properties) => TrackPlayer("set_once", properties);

        /// <summary>Adds these amounts to numeric player properties (missing ones start at 0).</summary>
        public void IncrementPlayerProperties(IDictionary<string, double> amounts)
        {
            if (amounts == null) return;
            var boxed = new Dictionary<string, object>();
            foreach (var pair in amounts) boxed[pair.Key] = pair.Value;
            TrackPlayer("add", boxed);
        }

        private void TrackPlayer(string operation, IDictionary<string, object> properties)
        {
            var clean = CleanFields(properties, true);
            if (clean == null || clean.Count == 0) return;
            var e = NewEvent("player");
            if (e == null) return;
            e.Remove("custom_fields");
            e[operation] = clean;
            Enqueue(e);
        }

        // ─── Events ────────────────────────────────────────────────

        /// <summary>
        /// A named event in Rainbow's own format: a snake_case name and typed properties (strings,
        /// numbers, booleans, lists of strings). Global fields and open scopes are always merged in,
        /// the event's own properties winning.
        /// </summary>
        public void TrackNamed(string name, IDictionary<string, object> properties, double? value)
        {
            if (name == null || !EventName.IsMatch(name)) { Warn("event name '" + name + "' isn't snake_case [a-z][a-z0-9_]{0,63}"); return; }
            var e = NewEvent("event", properties, true, true);
            if (e == null) return;
            e["event_id"] = name;
            if (value.HasValue && !double.IsNaN(value.Value) && !double.IsInfinity(value.Value)) e["value"] = value.Value;
            Enqueue(e);
        }

        public void TrackDesign(string eventId, double? value, IDictionary<string, object> fields = null, bool merge = false)
        {
            if (!ValidEventId(eventId, 5, "design")) return;
            var e = NewEvent("design", fields, merge);
            if (e == null) return;
            e["event_id"] = eventId;
            if (value.HasValue) e["value"] = value.Value;
            Enqueue(e);
        }

        public void TrackProgression(RAProgressionStatus status, string p1, string p2, string p3, int? score,
                                     IDictionary<string, object> fields = null, bool merge = false)
        {
            if (status == RAProgressionStatus.Undefined) { Warn("progression event needs a status"); return; }
            if (string.IsNullOrEmpty(p1)) { Warn("progression event needs progression01"); return; }
            if (!string.IsNullOrEmpty(p3) && string.IsNullOrEmpty(p2)) { Warn("progression03 needs progression02"); return; }

            string id = status + ":" + p1;
            if (!string.IsNullOrEmpty(p2)) id += ":" + p2;
            if (!string.IsNullOrEmpty(p3)) id += ":" + p3;
            if (!ValidEventId(id.Substring(id.IndexOf(':') + 1), 3, "progression")) return;

            var e = NewEvent("progression", fields, merge);
            if (e == null) return;
            e["event_id"] = id;
            // GA sends the attempt number on Complete/Fail; Rainbow doesn't use it, so it's left out
            if (score.HasValue && status != RAProgressionStatus.Start) e["score"] = score.Value;
            Enqueue(e);
        }

        public void TrackResource(RAResourceFlowType flow, string currency, float amount, string itemType, string itemId,
                                  IDictionary<string, object> fields = null, bool merge = false)
        {
            if (flow == RAResourceFlowType.Undefined) { Warn("resource event needs a flow type"); return; }
            if (string.IsNullOrEmpty(currency) || string.IsNullOrEmpty(itemType) || string.IsNullOrEmpty(itemId))
            {
                Warn("resource event needs a currency, item type and item id");
                return;
            }
            if (!(amount > 0) || float.IsInfinity(amount)) { Warn("resource event amount must be above 0"); return; }

            var e = NewEvent("resource", fields, merge);
            if (e == null) return;
            e["event_id"] = flow + ":" + currency + ":" + itemType + ":" + itemId;
            // Positive for sinks too (the flow is in the event id); Rainbow's reports accept either sign
            e["amount"] = (double)amount;
            Enqueue(e);
        }

        public void TrackBusiness(string currency, int amount, string itemType, string itemId, string cartType,
                                  IDictionary<string, object> fields = null, bool merge = false)
        {
            if (string.IsNullOrEmpty(currency) || string.IsNullOrEmpty(itemType) || string.IsNullOrEmpty(itemId))
            {
                Warn("business event needs a currency, item type and item id");
                return;
            }
            var e = NewEvent("business", fields, merge);
            if (e == null) return;

            int.TryParse(_store.GetString(TransactionNumKey), NumberStyles.Integer, CultureInfo.InvariantCulture, out int transaction);
            transaction++;
            _store.SetString(TransactionNumKey, transaction.ToString(CultureInfo.InvariantCulture));

            e["event_id"] = itemType + ":" + itemId;
            e["amount"] = amount;
            e["currency"] = currency;
            e["transaction_num"] = transaction;
            if (!string.IsNullOrEmpty(cartType)) e["cart_type"] = Truncate(cartType, 32);
            Enqueue(e);
        }

        /// <summary>
        /// A real-money purchase from a store SDK, with the price as the store gives it (4.99, not 499).
        /// Stores hand the same purchase over again after a crash or a restart, so a transaction id
        /// seen before is not counted twice (the last <see cref="MaxRecentPurchases"/> are remembered).
        /// Returns false when nothing was sent.
        /// </summary>
        public bool TrackPurchase(string currency, decimal price, string itemType, string itemId, string cartType,
                                  string transactionId, IDictionary<string, object> fields = null, bool merge = false)
        {
            if (price < 0 || price > 10000000m) { Warn("purchase price " + price.ToString(CultureInfo.InvariantCulture) + " is out of range"); return false; }
            if (string.IsNullOrEmpty(currency) || string.IsNullOrEmpty(itemType) || string.IsNullOrEmpty(itemId))
            {
                Warn("purchase needs a currency, item type and item id");
                return false;
            }
            if (!SubmissionEnabled && !CacheWhileDisabled) return false;

            if (!string.IsNullOrEmpty(transactionId))
            {
                lock (_lock)
                {
                    var recent = new List<string>((_store.GetString(RecentPurchasesKey) ?? "").Split(new[] { '\n' }, StringSplitOptions.RemoveEmptyEntries));
                    // Ids are compared by a short hash: receipts-as-ids can be long, and nothing readable needs to stay on the device
                    string mark = PurchaseMark(transactionId);
                    if (recent.Contains(mark))
                    {
                        _log.Info("[RainbowAnalytics] Purchase " + itemId + " was already reported (the store delivered it again); not counted twice.");
                        return false;
                    }
                    recent.Add(mark);
                    if (recent.Count > MaxRecentPurchases) recent.RemoveRange(0, recent.Count - MaxRecentPurchases);
                    _store.SetString(RecentPurchasesKey, string.Join("\n", recent.ToArray()));
                    _store.Save();
                }
            }

            // Rainbow's revenue reports read amounts in hundredths of the currency, whatever the currency
            int amount = (int)Math.Round(price * 100m, MidpointRounding.AwayFromZero);
            TrackBusiness(currency.ToUpperInvariant(), amount, itemType, itemId, cartType, fields, merge);
            return true;
        }

        private static string PurchaseMark(string transactionId)
        {
            // FNV-1a, 64 bit: stable across runs and platforms (string.GetHashCode is not)
            ulong hash = 14695981039346656037UL;
            foreach (char c in transactionId) { hash ^= c; hash *= 1099511628211UL; }
            return hash.ToString("x16", CultureInfo.InvariantCulture);
        }

        /// <summary>
        /// What one ad impression earned, as the ad SDK reports it: a named event "ad_revenue" whose
        /// value is the revenue, with the SDK, network, ad type, placement and currency as properties.
        /// Impressions that report no revenue (zero, negative or not a number) are skipped.
        /// </summary>
        public bool TrackAdRevenue(string sdkName, double revenue, string currency, RAAdType type, string placement,
                                   string network, string adUnit)
        {
            if (string.IsNullOrEmpty(sdkName)) { Warn("ad revenue needs the ad SDK's name"); return false; }
            if (double.IsNaN(revenue) || double.IsInfinity(revenue) || revenue <= 0) return false;

            var properties = new Dictionary<string, object>
            {
                ["ad_sdk_name"] = Truncate(sdkName.ToLowerInvariant(), 64),
                ["revenue"] = revenue,
                ["currency"] = string.IsNullOrEmpty(currency) ? "USD" : currency.ToUpperInvariant(),
            };
            if (type != RAAdType.Undefined) properties["ad_type"] = SnakeCase(type.ToString());
            if (!string.IsNullOrEmpty(placement)) properties["ad_placement"] = Truncate(placement, 64);
            if (!string.IsNullOrEmpty(network)) properties["ad_network"] = Truncate(network, 64);
            if (!string.IsNullOrEmpty(adUnit)) properties["ad_unit"] = Truncate(adUnit, 64);
            TrackNamed(AdRevenueEvent, properties, revenue);
            return true;
        }

        public void TrackError(RAErrorSeverity severity, string message, IDictionary<string, object> fields = null, bool merge = false)
        {
            var e = NewEvent("error", fields, merge);
            if (e == null) return;
            e["severity"] = SeverityName(severity);
            e["message"] = Truncate(message ?? "", MaxMessageLength);
            var crumbs = Breadcrumbs?.Snapshot();
            if (crumbs != null) e["breadcrumbs"] = crumbs;
            Enqueue(e);

            var tracked = ErrorTracked;
            if (tracked == null) return;
            try
            {
                tracked(new RAErrorReport
                {
                    EventUuid = (string)e["event_uuid"], Severity = severity, Message = (string)e["message"],
                    UserId = _userId, SessionId = _sessionId, Build = Build, Platform = _device.Platform
                });
            }
            catch (Exception ex) { _log.Warning("[RainbowAnalytics] An error listener threw: " + ex); }
        }

        /// <summary>
        /// An error captured from Unity's log (GA's "Submit Errors"). Each distinct message is sent
        /// once per session, up to <see cref="ClientOptions.MaxErrorsPerSession"/>.
        /// </summary>
        public void TrackLoggedError(RAErrorSeverity severity, string message)
        {
            message = Truncate(message ?? "", MaxMessageLength);
            lock (_lock)
            {
                if (_errorMessages.Count >= _options.MaxErrorsPerSession || !_errorMessages.Add(message)) return;
            }
            TrackError(severity, message);
        }

        public void TrackAd(RAAdAction action, RAAdType type, string sdkName, string placement, long? durationSeconds,
                            RAAdError? noAdReason, IDictionary<string, object> fields = null, bool merge = false)
        {
            if (action == RAAdAction.Undefined || type == RAAdType.Undefined) { Warn("ad event needs an action and a type"); return; }
            if (string.IsNullOrEmpty(sdkName) || string.IsNullOrEmpty(placement)) { Warn("ad event needs an SDK name and a placement"); return; }

            var e = NewEvent("ads", fields, merge);
            if (e == null) return;
            e["ad_action"] = SnakeCase(action.ToString());
            e["ad_type"] = SnakeCase(type.ToString());
            e["ad_sdk_name"] = Truncate(sdkName.ToLowerInvariant(), 64);
            e["ad_placement"] = Truncate(placement, 64);
            if (durationSeconds.HasValue) e["ad_duration"] = durationSeconds.Value;
            if (noAdReason.HasValue && noAdReason.Value != RAAdError.Undefined) e["ad_fallback_reason"] = SnakeCase(noAdReason.Value.ToString());
            Enqueue(e);
        }

        // ─── Remote configs and A/B tests ──────────────────────────

        // ─── Performance health ────────────────────────────────────

        /// <summary>
        /// Sends what the sampler measured since the last health event, with the device's hardware.
        /// endsSession adds the session's average frame rate.
        /// </summary>
        internal void SendHealth(bool endsSession)
        {
            float interval = _sinceHealth;
            _sinceHealth = 0;
            Dictionary<string, object> fields = Performance.TakeReport(endsSession, interval);
            if (fields == null) return;
            var e = NewEvent("health");
            if (e == null) return;
            foreach (var pair in fields) e[pair.Key] = pair.Value;
            if (TrackHardware)
            {
                if (!string.IsNullOrEmpty(_device.Device) && _device.Device != "unknown") e["hardware"] = _device.Device;
                if (!string.IsNullOrEmpty(_device.CpuModel)) e["cpu_model"] = _device.CpuModel;
                if (_device.CpuCores > 0) e["cpu_num_cores"] = _device.CpuCores;
                if (!string.IsNullOrEmpty(_device.GpuModel)) e["gpu_model"] = _device.GpuModel;
                if (_device.GpuMemoryMb > 0) e["gpu_memory_mb"] = _device.GpuMemoryMb;
                if (_device.SystemMemoryMb > 0) e["memory_sys_total"] = _device.SystemMemoryMb;
                string resolution = Resolution?.Invoke();
                if (!string.IsNullOrEmpty(resolution)) e["resolution"] = resolution;
            }
            Add(e);
        }

        /// <summary>A load (level, menu, save) and how long it took; sent with the next health event.</summary>
        public void TrackLoadTime(string name, double seconds)
        {
            if (!Performance.AddLoad(name, seconds * 1000d))
                Warn("load time needs a name and a duration of zero seconds or more");
        }

        internal sealed class RemoteConfig
        {
            public string Key;
            public string Value;
            public string Id;
            public long Vsn;
            public long? StartTs;
            public long? EndTs;
        }

        /// <summary>
        /// Values that win over what Rainbow sent, for trying a config out in the editor. Null in builds.
        /// </summary>
        internal IDictionary<string, string> ConfigOverrides;

        public string GetRemoteConfigValue(string key, string defaultValue)
        {
            if (string.IsNullOrEmpty(key)) return defaultValue;
            var overrides = ConfigOverrides;
            if (overrides != null && overrides.TryGetValue(key, out string overridden)) return overridden ?? defaultValue;
            long now = NowSeconds();
            foreach (var config in _configs)
                if (config.Key == key && IsLive(config, now)) return config.Value ?? defaultValue;
            return defaultValue;
        }

        /// <summary>The live configs as a JSON object of key → value, like GA's GetRemoteConfigsContentAsString.</summary>
        public string RemoteConfigsAsJson()
        {
            var content = new Dictionary<string, object>();
            long now = NowSeconds();
            foreach (var config in _configs)
                if (IsLive(config, now)) content[config.Key] = config.Value;
            var overrides = ConfigOverrides;
            if (overrides != null)
                foreach (var pair in overrides) content[pair.Key] = pair.Value;
            return Json.Write(content);
        }

        private static bool IsLive(RemoteConfig config, long now) =>
            (!config.StartTs.HasValue || config.StartTs.Value <= now) && (!config.EndTs.HasValue || config.EndTs.Value > now);

        private void RequestInit()
        {
            if (!_options.RemoteConfigs) return;
            string body = Json.Write(new Dictionary<string, object>
            {
                ["user_id"] = _userId,
                ["sdk_version"] = RainbowAnalyticsInfo.SdkVersion,
                ["os_version"] = _device.OsVersion,
                ["platform"] = _device.Platform,
                ["build"] = Build,
                ["session_num"] = _sessionNum,
                ["random_salt"] = _sessionNum,
                ["configs_hash"] = _store.GetString(SdkConfigKey) == null ? "" : ConfigsHashFromCache(),
            });
            byte[] bytes = Encoding.UTF8.GetBytes(body);
            _transport.Post(Host + "/remote_configs/v1/init?game_key=" + Uri.EscapeDataString(_options.GameKey ?? ""),
                            bytes, Sign(bytes), HandleInitResponse);
        }

        internal void HandleInitResponse(long code, string text)
        {
            if (code == 401)
            {
                WarnUnauthorized();
                MarkConfigsReady();
                return;
            }

            var response = (code == 200 || code == 201) ? Json.Read(text) as Dictionary<string, object> : null;
            if (response == null)
            {
                // Offline or the server had a problem: carry on with the cached configs
                _log.Verbose("[RainbowAnalytics] Init request failed (" + code + "); using cached remote configs.");
                MarkConfigsReady();
                return;
            }

            if (response.TryGetValue("server_ts", out object ts) && ts is long serverTs)
            {
                long offset = serverTs - DateTimeOffset.UtcNow.ToUnixTimeSeconds();
                // Ignore small drift, like GA
                System.Threading.Interlocked.Exchange(ref _serverOffsetSeconds, Math.Abs(offset) > 10 ? offset : 0);
            }

            // Rainbow says whether the game takes crash screenshots (GameAnalytics' servers don't)
            if (response.TryGetValue("attachments", out object attachments) && attachments is bool takesAttachments)
                AttachmentsEnabled = takesAttachments;
            if (response.TryGetValue("crash_reports", out object crashReports) && crashReports is bool takesCrashReports)
                CrashReportsEnabled = takesCrashReports;

            // Older servers answer init without configs: keep whatever we had
            if (response.ContainsKey("configs"))
            {
                ApplySdkConfig(response);
                _store.SetString(SdkConfigKey, Json.Write(new Dictionary<string, object>
                {
                    ["configs"] = response["configs"],
                    ["ab_id"] = _abId,
                    ["ab_variant_id"] = _abVariantId,
                    ["configs_hash"] = response.TryGetValue("configs_hash", out object hash) ? hash as string ?? "" : "",
                }));
                _store.Save();
            }
            MarkConfigsReady();
        }

        private void MarkConfigsReady()
        {
            RemoteConfigsReady = true;
            try { RemoteConfigsUpdated?.Invoke(); }
            catch (Exception e) { _log.Warning("[RainbowAnalytics] A remote configs listener threw: " + e); }
        }

        private void LoadCachedSdkConfig()
        {
            if (Json.Read(_store.GetString(SdkConfigKey)) is Dictionary<string, object> cached) ApplySdkConfig(cached);
        }

        private string ConfigsHashFromCache() =>
            Json.Read(_store.GetString(SdkConfigKey)) is Dictionary<string, object> cached &&
            cached.TryGetValue("configs_hash", out object hash) ? hash as string ?? "" : "";

        private void ApplySdkConfig(Dictionary<string, object> source)
        {
            var configs = new List<RemoteConfig>();
            if (source.TryGetValue("configs", out object list) && list is List<object> items)
            {
                foreach (var item in items)
                {
                    if (!(item is Dictionary<string, object> c) || !(c.TryGetValue("key", out object key) && key is string k) || k.Length == 0)
                        continue;
                    configs.Add(new RemoteConfig
                    {
                        Key = k,
                        Value = c.TryGetValue("value", out object v) ? ConfigValueString(v) : null,
                        Id = c.TryGetValue("id", out object id) ? id as string : null,
                        Vsn = c.TryGetValue("vsn", out object vsn) && vsn is long n ? n : 0,
                        StartTs = c.TryGetValue("start_ts", out object s) && s is long start ? start : (long?)null,
                        EndTs = c.TryGetValue("end_ts", out object end) && end is long e ? e : (long?)null,
                    });
                }
            }
            lock (_lock)
            {
                _configs = configs;
                _abId = source.TryGetValue("ab_id", out object ab) ? ab as string ?? "" : "";
                _abVariantId = source.TryGetValue("ab_variant_id", out object variant) ? variant as string ?? "" : "";
            }
        }

        private static string ConfigValueString(object value)
        {
            if (value == null) return null;
            if (value is string s) return s;
            if (value is bool b) return b ? "true" : "false";
            if (value is long l) return l.ToString(CultureInfo.InvariantCulture);
            if (value is double d) return d.ToString("R", CultureInfo.InvariantCulture);
            return Json.Write(value);
        }

        // ─── Building and queueing events ──────────────────────────

        // Returns null when events are switched off and not being cached
        private Dictionary<string, object> NewEvent(string category, IDictionary<string, object> fields = null, bool merge = false, bool typed = false)
        {
            if (!SubmissionEnabled && !CacheWhileDisabled) return null;

            var e = new Dictionary<string, object>
            {
                ["v"] = 2,
                ["category"] = category,
                ["event_uuid"] = Guid.NewGuid().ToString(),
                ["user_id"] = _userId,
                ["client_ts"] = NowSeconds(),
                ["sdk_version"] = RainbowAnalyticsInfo.SdkVersion,
                ["os_version"] = _device.OsVersion,
                ["manufacturer"] = _device.Manufacturer,
                ["device"] = _device.Device,
                ["platform"] = _device.Platform,
                ["session_id"] = _sessionId,
                ["session_num"] = _sessionNum,
                ["build"] = Build,
                ["engine_version"] = _device.EngineVersion,
                ["connection_type"] = ConnectionType,
            };
            if (_options.Development) e["environment"] = "development";
            string steamAppId = SteamAppId, edition = Edition;
            if (!string.IsNullOrEmpty(steamAppId)) e["steam_app_id"] = steamAppId;
            if (!string.IsNullOrEmpty(edition)) e["edition"] = edition;

            lock (_lock)
            {
                for (int i = 0; i < 3; i++)
                    if (_dimensions[i] != null) e[DimensionKeys[i]] = _dimensions[i];

                if (_abId.Length > 0)
                {
                    e["ab_id"] = _abId;
                    e["ab_variant_id"] = _abVariantId;
                }

                if (_configs.Count > 0)
                {
                    long now = NowSeconds();
                    var annotations = new List<object>();
                    foreach (var config in _configs)
                    {
                        if (!IsLive(config, now) || string.IsNullOrEmpty(config.Id)) continue;
                        annotations.Add(new Dictionary<string, object> { ["key"] = config.Key, ["id"] = config.Id, ["vsn"] = config.Vsn });
                    }
                    if (annotations.Count > 0) e["configurations_v3"] = annotations;
                }

                // User events (session start) carry no custom fields in GA either
                if (category != "user" && category != "session_end" && category != "player" && category != "health")
                {
                    var custom = WithScopes(MergeFields(CleanFields(fields, typed), merge), fields);
                    if (custom != null && custom.Count > 0) e["custom_fields"] = custom;
                }
            }
            Annotate?.Invoke(category, e);
            return e;
        }

        // GA's rule: an event's own fields replace the global ones, unless merge is set
        private Dictionary<string, object> MergeFields(Dictionary<string, object> own, bool merge)
        {
            if (own == null || own.Count == 0) return _globalFields.Count > 0 ? new Dictionary<string, object>(_globalFields) : null;
            if (!merge) return own;

            var merged = new Dictionary<string, object>(_globalFields);
            foreach (var pair in own)
            {
                if (merged.Count >= MaxCustomFields && !merged.ContainsKey(pair.Key)) break;
                merged[pair.Key] = pair.Value;
            }
            return merged;
        }

        // Open scopes go under the event's own fields and over the global ones. A scope field the
        // event passes itself is left to the event. Run events also get run_clock_s.
        private Dictionary<string, object> WithScopes(Dictionary<string, object> custom, IDictionary<string, object> own)
        {
            if (_scopes.Count == 0) return custom;
            var merged = custom == null ? new Dictionary<string, object>() : new Dictionary<string, object>(custom);
            foreach (var scope in _scopes)
                foreach (var pair in scope.Value)
                    if ((own == null || !own.ContainsKey(pair.Key)) && (merged.Count < MaxCustomFields || merged.ContainsKey(pair.Key)))
                        merged[pair.Key] = pair.Value;
            if (_runStartedUtc.HasValue && (own == null || !own.ContainsKey("run_clock_s")) && merged.Count < MaxCustomFields)
                merged["run_clock_s"] = Math.Round(Math.Max(0, (UtcNow() - _runStartedUtc.Value).TotalSeconds), 1);
            return merged;
        }

        // typed: Rainbow's own events keep booleans as booleans and take lists of strings. GameAnalytics
        // events keep GA's rules (strings and numbers, booleans as "true"/"false").
        private Dictionary<string, object> CleanFields(IDictionary<string, object> fields, bool typed = false)
        {
            if (fields == null || fields.Count == 0) return null;
            var clean = new Dictionary<string, object>();
            foreach (var pair in fields)
            {
                if (clean.Count >= MaxCustomFields) { Warn("only the first " + MaxCustomFields + " custom fields are sent"); break; }
                if (pair.Key == null || !CustomFieldKey.IsMatch(pair.Key)) { Warn("custom field key '" + pair.Key + "' isn't [A-Za-z0-9_]{1,64}"); continue; }
                object v = pair.Value;
                if (v is string s) clean[pair.Key] = Truncate(s, MaxCustomFieldString);
                else if (v is bool b) clean[pair.Key] = typed ? (object)b : (b ? "true" : "false");
                else if (v is int || v is long || v is float || v is double || v is short || v is decimal || v is uint)
                {
                    double d = Convert.ToDouble(v, CultureInfo.InvariantCulture);
                    if (double.IsNaN(d) || double.IsInfinity(d)) Warn("custom field '" + pair.Key + "' must be a finite number");
                    else clean[pair.Key] = d;
                }
                else if (typed && v is IEnumerable<string> list)
                {
                    var items = new List<object>();
                    foreach (string item in list)
                    {
                        if (item == null) continue;
                        if (items.Count >= MaxListItems) { Warn("only the first " + MaxListItems + " items of '" + pair.Key + "' are sent"); break; }
                        items.Add(Truncate(item, MaxCustomFieldString));
                    }
                    clean[pair.Key] = items;
                }
                else Warn("custom field '" + pair.Key + "' must be a string, a number" + (typed ? ", a boolean or a list of strings" : ""));
            }
            return clean;
        }

        private void Enqueue(Dictionary<string, object> e)
        {
            ReportDroppedRepeats();
            if (Repeated(e)) return;
            Add(e);
        }

        private void Add(Dictionary<string, object> e)
        {
            string json = Json.Write(e);
            lock (_lock)
            {
                if (_queue.Count >= MaxQueuedEvents)
                {
                    // The oldest event goes. If a send is carrying it, one fewer is left to remove afterwards
                    _queue.RemoveAt(0);
                    if (_inFlight > 0) _inFlight--;
                }
                _queue.Add(json);
            }
            if (Verbose) _log.Verbose("[RainbowAnalytics] Queued " + json);
            Observer?.Queued(json);
        }

        // Counts this event against its kind's per-minute allowance; true when it's over
        private bool Repeated(Dictionary<string, object> e)
        {
            object category, eventId;
            e.TryGetValue("category", out category);
            e.TryGetValue("event_id", out eventId);
            if ((string)category == "user" || (string)category == "session_end") return false;

            string key = category + "\n" + eventId;
            int count;
            bool firstTime;
            lock (_lock)
            {
                _repeats.TryGetValue(key, out count);
                _repeats[key] = ++count;
                firstTime = count > MaxRepeatsPerMinute && _warnedRepeats.Add(key);
            }
            if (count <= MaxRepeatsPerMinute) return false;
            if (firstTime)
            {
                Observer?.Refused("'" + (eventId ?? category) + "' was sent more than " + MaxRepeatsPerMinute + " times in a minute; further repeats are dropped");
                _log.Warning("[RainbowAnalytics] '" + (eventId ?? category) + "' was sent more than " + MaxRepeatsPerMinute +
                             " times in a minute, so further repeats are dropped. Is it being sent every frame?");
            }
            return true;
        }

        // When the minute turns over, sends one summary event per kind that went over its allowance
        private void ReportDroppedRepeats()
        {
            long minute = UtcNow().Ticks / TimeSpan.TicksPerMinute;
            var dropped = new List<KeyValuePair<string, int>>();
            lock (_lock)
            {
                if (minute == _repeatMinute) return;
                _repeatMinute = minute;
                foreach (var pair in _repeats)
                    if (pair.Value > MaxRepeatsPerMinute) dropped.Add(new KeyValuePair<string, int>(pair.Key, pair.Value - MaxRepeatsPerMinute));
                _repeats.Clear();
            }
            foreach (var pair in dropped)
            {
                string[] parts = pair.Key.Split(new[] { '\n' }, 2);
                var e = NewEvent("event", new Dictionary<string, object>
                {
                    ["dropped_category"] = parts[0],
                    ["dropped_event_id"] = parts.Length > 1 ? parts[1] : "",
                    ["dropped_count"] = pair.Value
                }, false, true);
                if (e == null) continue;
                e["event_id"] = RepeatsDroppedEvent;
                Add(e);
            }
        }

        // ─── Sending ───────────────────────────────────────────────

        private string Host => (_options.Host ?? RainbowAnalyticsInfo.DefaultHost).TrimEnd('/');
        private string EventsUrl => Host + "/v2/" + Uri.EscapeDataString(_options.GameKey ?? "") + "/events";

        public void Flush() => Flush(false);

        // inBackground: the routine flush during play. The batch is joined, encoded and signed on a
        // background thread, and posted from the main thread on the next Tick. Everything else
        // (pause, focus loss, a manual flush) does it all right now.
        private void Flush(bool inBackground)
        {
            // A batch a background job finished preparing goes out now, not on a Tick that a
            // paused game may never get
            if (!inBackground) RunMainThreadWork();
            if (_flushing || !SubmissionEnabled) return;
            List<string> batch = TakeBatch();
            if (batch == null) return;

            _flushing = true;
            var background = Background;
            if (!inBackground || background == null)
            {
                byte[] body = Body(batch);
                Post(batch, body, Sign(body));
                return;
            }
            background(() =>
            {
                try
                {
                    byte[] body = Body(batch);
                    string signature = Sign(body);
                    OnMainThread(() => Post(batch, body, signature));
                }
                catch (Exception e)
                {
                    // The batch stays queued; the next flush tries again
                    OnMainThread(() =>
                    {
                        _flushing = false;
                        lock (_lock) _inFlight = 0;
                        _log.Warning("[RainbowAnalytics] Couldn't prepare a batch: " + e.Message);
                    });
                }
            });
        }

        private void Post(List<string> batch, byte[] body, string signature)
        {
            _transport.Post(EventsUrl, body, signature, (code, text) =>
            {
                _flushing = false;
                Observer?.Answered(batch, code, text);
                if (!IsFinal(code))
                {
                    // Offline or a server error: the batch stays queued for the next flush
                    lock (_lock) _inFlight = 0;
                    if (Verbose) _log.Verbose("[RainbowAnalytics] Send failed (" + code + "); will retry.");
                    return;
                }

                RemoveSent(batch.Count);
                if (code == 401) WarnUnauthorized();
                else if (code != 200) _log.Warning("[RainbowAnalytics] Rainbow rejected events (" + code + "): " + Truncate(text ?? "", 500));

                // More waiting? Keep going rather than waiting for the next tick.
                if (code == 200 && QueuedCount > 0) Flush();
            });
        }

        // 200 = stored. 400 = stored except the events it lists, which would fail again; 401 and
        // 413 won't get better by retrying either. Anything else (offline, 5xx) is retried.
        private static bool IsFinal(long code) => code == 200 || code == 400 || code == 401 || code == 413;

        // The oldest events, up to a batch, left in the queue until the server has answered
        private List<string> TakeBatch()
        {
            lock (_lock)
            {
                _inFlight = Math.Min(MaxBatchSize, _queue.Count);
                return _inFlight == 0 ? null : _queue.GetRange(0, _inFlight);
            }
        }

        private void RemoveSent(int count)
        {
            // If the queue overflowed meanwhile, some of the batch was already dropped (see Add)
            lock (_lock)
            {
                _queue.RemoveRange(0, Math.Min(Math.Min(count, _inFlight), _queue.Count));
                _inFlight = 0;
            }
        }

        // "[e1,e2,...]" written straight into the bytes, without first building the batch as one big string
        internal static byte[] Body(List<string> batch)
        {
            int size = 2 + Math.Max(0, batch.Count - 1);
            foreach (string json in batch) size += Encoding.UTF8.GetByteCount(json);
            var body = new byte[size];
            int at = 0;
            body[at++] = (byte)'[';
            for (int i = 0; i < batch.Count; i++)
            {
                if (i > 0) body[at++] = (byte)',';
                at += Encoding.UTF8.GetBytes(batch[i], 0, batch[i].Length, body, at);
            }
            body[at] = (byte)']';
            return body;
        }

        internal string Sign(byte[] body)
        {
            using (var hmac = new HMACSHA256(Encoding.UTF8.GetBytes(_options.SecretKey ?? "")))
                return Convert.ToBase64String(hmac.ComputeHash(body));
        }

        private void WarnUnauthorized()
        {
            if (_warnedUnauthorized) return;
            _warnedUnauthorized = true;
            _log.Warning("[RainbowAnalytics] Rainbow refused the game key or secret key (401). Check the keys in the Rainbow Analytics settings.");
        }

        // ─── Unsent events on disk ─────────────────────────────────

        public void SavePending()
        {
            if (_options.PendingInStore)
            {
                string[] newest;
                lock (_lock)
                {
                    int skip = Math.Max(0, _queue.Count - MaxStoredPendingEvents);
                    newest = _queue.GetRange(skip, _queue.Count - skip).ToArray();
                }
                _store.SetString(PendingKey, newest.Length == 0 ? "" : string.Join("\n", newest));
                return;
            }
            if (string.IsNullOrEmpty(_options.PendingFilePath)) return;
            try
            {
                // One writer at a time, and each takes its snapshot inside the lock, so whichever
                // write finishes last holds the newest queue (a background save can overlap a pause)
                lock (_fileLock)
                {
                    string[] lines;
                    lock (_lock) lines = _queue.ToArray();
                    if (lines.Length == 0)
                    {
                        if (File.Exists(_options.PendingFilePath)) File.Delete(_options.PendingFilePath);
                        return;
                    }
                    File.WriteAllLines(_options.PendingFilePath, lines);
                }
            }
            catch (Exception e) { _log.Warning("[RainbowAnalytics] Couldn't save unsent events: " + e.Message); }
        }

        private void LoadPending()
        {
            if (_options.PendingInStore)
            {
                string saved = _store.GetString(PendingKey);
                if (string.IsNullOrEmpty(saved)) return;
                lock (_lock)
                {
                    foreach (var line in saved.Split('\n'))
                        if (line.StartsWith("{", StringComparison.Ordinal) && _queue.Count < MaxQueuedEvents) _queue.Add(line);
                }
                _store.SetString(PendingKey, "");
                return;
            }
            if (string.IsNullOrEmpty(_options.PendingFilePath)) return;
            try
            {
                if (!File.Exists(_options.PendingFilePath)) return;
                var lines = File.ReadAllLines(_options.PendingFilePath);
                lock (_lock)
                {
                    foreach (var line in lines)
                        if (line.StartsWith("{", StringComparison.Ordinal) && _queue.Count < MaxQueuedEvents) _queue.Add(line);
                }
                File.Delete(_options.PendingFilePath);
            }
            catch (Exception e) { _log.Warning("[RainbowAnalytics] Couldn't load unsent events: " + e.Message); }
        }

        // ─── Helpers ───────────────────────────────────────────────

        private long NowSeconds() => ToUnix(UtcNow()) + System.Threading.Interlocked.Read(ref _serverOffsetSeconds);

        private bool ValidEventId(string id, int maxParts, string kind)
        {
            if (string.IsNullOrEmpty(id)) { Warn(kind + " event needs an event id"); return false; }
            string[] parts = id.Split(':');
            if (parts.Length > maxParts) { Warn(kind + " event id '" + id + "' has more than " + maxParts + " parts"); return false; }
            // GA also limits parts to ASCII letters, digits and a few symbols; Rainbow takes any
            // characters, so only the shape is checked
            foreach (var part in parts)
            {
                if (part.Length == 0 || part.Length > 64)
                {
                    Warn(kind + " event id '" + id + "': each part must be 1-64 characters");
                    return false;
                }
            }
            return true;
        }

        private void Warn(string message)
        {
            _log.Warning("[RainbowAnalytics] Event not sent: " + message);
            Observer?.Refused(message);
        }

        internal static string SeverityName(RAErrorSeverity severity)
        {
            switch (severity)
            {
                case RAErrorSeverity.Debug: return "debug";
                case RAErrorSeverity.Warning: return "warning";
                case RAErrorSeverity.Error: return "error";
                case RAErrorSeverity.Critical: return "critical";
                default: return "info";
            }
        }

        // RewardedVideo → rewarded_video, as GA's wire format spells them
        private static string SnakeCase(string name)
        {
            var sb = new StringBuilder(name.Length + 4);
            for (int i = 0; i < name.Length; i++)
            {
                char c = name[i];
                if (char.IsUpper(c) && i > 0) sb.Append('_');
                sb.Append(char.ToLowerInvariant(c));
            }
            return sb.ToString();
        }

        private static string Truncate(string s, int max) => s.Length <= max ? s : s.Substring(0, max);
    }
}
