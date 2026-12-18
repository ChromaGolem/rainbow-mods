using System;
using System.Collections.Generic;

namespace RainbowAnalyticsSDK.Core
{
    // The client core (RainbowClient) is plain C#. Unity is plugged in through these, which
    // also lets the core run under tests without the engine.

    /// <summary>Sends signed POSTs. <c>done</c> gets the HTTP status (0 when there was no response) and the body.</summary>
    internal interface ITransport
    {
        void Post(string url, byte[] body, string authorization, Action<long, string> done);

        /// <summary>
        /// Best-effort synchronous send for app quit. Returns false when the platform can't
        /// block (WebGL) or the send didn't finish in time.
        /// </summary>
        bool TrySendBlocking(string url, byte[] body, string authorization, int timeoutMs, out long code);
    }

    /// <summary>Small persistent key/value store (PlayerPrefs in Unity).</summary>
    internal interface IStore
    {
        string GetString(string key);
        void SetString(string key, string value);
        void Save();
    }

    internal interface ILog
    {
        void Info(string message);
        void Verbose(string message);
        void Warning(string message);
    }

    /// <summary>
    /// Watches what the client does with each event, for the editor's Event Viewer. Calls can come
    /// from any thread. Never set in player builds.
    /// </summary>
    internal interface IClientObserver
    {
        /// <summary>An event was accepted into the queue, as the JSON that will be sent.</summary>
        void Queued(string json);

        /// <summary>A call was refused before it became an event (bad name, too many repeats).</summary>
        void Refused(string reason);

        /// <summary>The server answered a batch: 200 stored, 400 stored except the events its body lists, 0 no connection.</summary>
        void Answered(IList<string> batch, long code, string body);
    }

    /// <summary>Device annotations, read once on the main thread at startup.</summary>
    internal sealed class DeviceInfo
    {
        public string Platform = "unknown";
        public string OsVersion = "unknown 0.0.0";
        public string Device = "unknown";
        public string Manufacturer = "unknown";
        public string Build = "0.0.0";
        public string EngineVersion = "unity 0.0.0";
        // Hardware, for health events. Empty or 0 when the platform doesn't say.
        public string CpuModel = "";
        public int CpuCores;
        public string GpuModel = "";
        public int GpuMemoryMb;
        public int SystemMemoryMb;
    }

    internal sealed class ClientOptions
    {
        public string Host = RainbowAnalyticsInfo.DefaultHost;
        public string GameKey = "";
        public string SecretKey = "";
        public int MaxErrorsPerSession = 10;
        /// <summary>
        /// How long quitting may wait for the last batch to reach Rainbow. 0 never waits: the batch
        /// is saved and goes out on the next launch (which a player who never returns won't have).
        /// </summary>
        public int QuitSendTimeoutMs = 2000;
        public bool ManualSessionHandling;
        /// <summary>Fetch remote configs (init) at each session start. Off for mod keys, which have none.</summary>
        public bool RemoteConfigs = true;
        /// <summary>File that unsent events are saved to on pause and quit. Null turns that off.</summary>
        public string PendingFilePath;
        /// <summary>
        /// Keep unsent events in the store (PlayerPrefs) instead of the file: WebGL, where files
        /// in persistentDataPath only reach IndexedDB if the page syncs them.
        /// </summary>
        public bool PendingInStore;
        /// <summary>
        /// Marks every event as development traffic. Rainbow keeps it out of the game's reports and
        /// shows it under the game's development data instead.
        /// </summary>
        public bool Development;
        /// <summary>
        /// Report a session that ended without a quit while the game was in the foreground as a
        /// crash on the next launch. Off on WebGL (tabs close without a quit) and in the editor.
        /// </summary>
        public bool DetectCrashes;
        /// <summary>
        /// Send the platform's own crash file (a minidump, Android tombstone or ANR trace, Apple
        /// crash report) beside a crash found on the next launch. Needs DetectCrashes.
        /// </summary>
        public bool SendCrashReports;
    }
}
