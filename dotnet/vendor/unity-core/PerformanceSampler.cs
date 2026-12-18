using System;
using System.Collections.Generic;

namespace RainbowAnalyticsSDK.Core
{
    /// <summary>
    /// Counts frame rate, memory and load times between health reports. Engine-free: the Unity
    /// layer feeds it frame times and hands it functions that read memory.
    ///
    /// Frame rate is counted per second of play: each second's average FPS goes into a histogram
    /// of 121 slots (0 to 120, the last meaning 120 or more), the same <c>fps_data_table</c>
    /// GameAnalytics' performance event sends. Frames longer than <see cref="MaxFrameSeconds"/>
    /// (loading stalls, the app in the background) end the current second without counting it.
    /// </summary>
    internal sealed class PerformanceSampler
    {
        public const int MaxFps = 120;
        public const float MaxFrameSeconds = 2f;
        public const float MemorySampleSeconds = 5f;
        public const int MaxLoadsPerReport = 20;
        public const int MaxLoadNameLength = 60;
        private const double BytesPerMb = 1024d * 1024d;

        private readonly int[] _fps = new int[MaxFps + 1];
        private int _seconds;
        private double _fpsSum;
        private long _sessionSeconds;
        private double _sessionFpsSum;

        private double _frames;
        private double _elapsed;
        private float _sinceMemory = MemorySampleSeconds;

        private double _memoryPeakMb;
        private double _memoryLastMb;
        private double _managedPeakMb;

        private readonly List<KeyValuePair<string, double>> _loads = new List<KeyValuePair<string, double>>();
        private double? _bootMs;

        public bool TrackFps = true;
        public bool TrackMemory = true;

        /// <summary>The app's allocated memory in bytes, or 0 when the platform can't tell.</summary>
        public Func<long> AppMemoryBytes;
        /// <summary>The managed (C#) heap in bytes, or 0 when unknown.</summary>
        public Func<long> ManagedMemoryBytes;

        /// <summary>One frame's unscaled duration, in seconds.</summary>
        public void AddFrame(float deltaSeconds)
        {
            if (deltaSeconds <= 0 || float.IsNaN(deltaSeconds) || float.IsInfinity(deltaSeconds)) return;
            if (deltaSeconds > MaxFrameSeconds)
            {
                // A stall or a pause, not play: drop the second in progress
                _frames = 0;
                _elapsed = 0;
                return;
            }

            if (TrackFps)
            {
                _frames++;
                _elapsed += deltaSeconds;
                if (_elapsed >= 1d)
                {
                    double fps = _frames / _elapsed;
                    int seconds = (int)Math.Floor(_elapsed);
                    AddSeconds(fps, seconds);
                    // Carry the leftover fraction of a second (and its share of frames), so play time
                    // adds up over long sessions
                    _elapsed -= seconds;
                    _frames = fps * _elapsed;
                }
            }

            if (TrackMemory)
            {
                _sinceMemory += deltaSeconds;
                if (_sinceMemory >= MemorySampleSeconds) SampleMemory();
            }
        }

        /// <summary>Adds seconds of play at a frame rate (used by AddFrame; public for tests and custom loops).</summary>
        public void AddSeconds(double fps, int seconds)
        {
            if (seconds <= 0 || double.IsNaN(fps) || fps < 0) return;
            int slot = (int)Math.Min(MaxFps, Math.Round(fps, MidpointRounding.AwayFromZero));
            _fps[slot] += seconds;
            _seconds += seconds;
            _fpsSum += Math.Min(fps, MaxFps) * seconds;
        }

        public void SampleMemory()
        {
            _sinceMemory = 0;
            double app = Megabytes(AppMemoryBytes);
            if (app > 0)
            {
                _memoryLastMb = app;
                if (app > _memoryPeakMb) _memoryPeakMb = app;
            }
            double managed = Megabytes(ManagedMemoryBytes);
            if (managed > _managedPeakMb) _managedPeakMb = managed;
        }

        /// <summary>The game's memory right now in bytes, or 0 when the platform doesn't say.</summary>
        public long CurrentAppMemoryBytes()
        {
            try { return AppMemoryBytes == null ? 0 : Math.Max(0, AppMemoryBytes()); }
            catch (Exception) { return 0; }
        }

        private static double Megabytes(Func<long> read)
        {
            if (read == null) return 0;
            try
            {
                long bytes = read();
                return bytes > 0 ? bytes / BytesPerMb : 0;
            }
            catch (Exception)
            {
                return 0;
            }
        }

        /// <summary>A named load (a level, a menu, a save) and how long it took.</summary>
        public bool AddLoad(string name, double milliseconds)
        {
            if (string.IsNullOrEmpty(name) || double.IsNaN(milliseconds) || double.IsInfinity(milliseconds) || milliseconds < 0) return false;
            name = name.Trim();
            if (name.Length == 0) return false;
            if (name.Length > MaxLoadNameLength) name = name.Substring(0, MaxLoadNameLength);
            if (_loads.Count >= MaxLoadsPerReport) _loads.RemoveAt(0);
            _loads.Add(new KeyValuePair<string, double>(name, milliseconds));
            return true;
        }

        /// <summary>Start-up time, sent once with the next report.</summary>
        public void SetBoot(double milliseconds)
        {
            if (milliseconds > 0 && !double.IsNaN(milliseconds) && !double.IsInfinity(milliseconds)) _bootMs = milliseconds;
        }

        public int IntervalSeconds => _seconds;

        /// <summary>
        /// The health event's fields since the last report, then starts a new interval. Null when
        /// there's nothing to report. <paramref name="endsSession"/> adds the session's average FPS
        /// and starts the session totals over.
        /// </summary>
        public Dictionary<string, object> TakeReport(bool endsSession, double intervalSeconds)
        {
            _sessionSeconds += _seconds;
            _sessionFpsSum += _fpsSum;

            bool hasMemory = _memoryPeakMb > 0;
            bool hasSession = endsSession && _sessionSeconds > 0;
            if (_seconds == 0 && !hasMemory && _loads.Count == 0 && !_bootMs.HasValue && !hasSession)
            {
                if (endsSession) ResetSession();
                return null;
            }

            var fields = new Dictionary<string, object> { ["interval_s"] = Math.Round(Math.Max(0, intervalSeconds), 1) };
            if (_seconds > 0)
            {
                var table = new List<object>(MaxFps + 1);
                foreach (int count in _fps) table.Add((long)count);
                fields["fps_data_table"] = table;
                fields["fps_avg"] = Math.Round(_fpsSum / _seconds, 1);
            }
            if (hasSession) fields["session_fps_avg"] = Math.Round(_sessionFpsSum / _sessionSeconds, 1);
            if (hasMemory)
            {
                fields["memory_app_peak"] = Math.Round(_memoryPeakMb);
                fields["memory_app_used"] = Math.Round(_memoryLastMb);
                if (_managedPeakMb > 0) fields["memory_managed_peak"] = Math.Round(_managedPeakMb);
            }
            if (_bootMs.HasValue) fields["boot_ms"] = Math.Round(_bootMs.Value);
            if (_loads.Count > 0)
            {
                var loads = new List<object>();
                foreach (var load in _loads)
                    loads.Add(new Dictionary<string, object> { ["name"] = load.Key, ["ms"] = Math.Round(load.Value) });
                fields["load_times"] = loads;
            }

            ClearInterval();
            if (endsSession) ResetSession();
            return fields;
        }

        private void ClearInterval()
        {
            Array.Clear(_fps, 0, _fps.Length);
            _seconds = 0;
            _fpsSum = 0;
            _memoryPeakMb = 0;
            _memoryLastMb = 0;
            _managedPeakMb = 0;
            _loads.Clear();
            _bootMs = null;
        }

        /// <summary>Starts the session totals over (a new session).</summary>
        public void ResetSession()
        {
            _sessionSeconds = 0;
            _sessionFpsSum = 0;
            _frames = 0;
            _elapsed = 0;
        }
    }
}
