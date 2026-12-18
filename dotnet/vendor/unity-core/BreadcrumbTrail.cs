using System;
using System.Collections.Generic;

namespace RainbowAnalyticsSDK.Core
{
    /// <summary>
    /// The last few things that happened before an error, kept in memory and sent with each error
    /// event: Unity log lines, scene loads, and the game's own notes (RainbowAnalytics.AddBreadcrumb).
    /// Log lines and notes have separate rings, so a chatty log can't push the game's notes out.
    /// Nothing here is sent on its own or counts as an analytics event.
    ///
    /// Safe to call from any thread: Unity reports log lines on whichever thread logged them.
    /// </summary>
    internal sealed class BreadcrumbTrail
    {
        public const int DefaultMaxLogLines = 30;
        public const int MaxNotes = 20;
        public const int MaxMessageLength = 300;
        public const int MaxCategoryLength = 64;

        private struct Entry
        {
            public string Type;
            public string Level;
            public string Message;
            public string Category;
            public DateTime AtUtc;
        }

        private readonly object _lock = new object();
        private readonly Queue<Entry> _logs = new Queue<Entry>();
        private readonly Queue<Entry> _notes = new Queue<Entry>();
        private int _maxLogLines = DefaultMaxLogLines;

        internal Func<DateTime> UtcNow = () => DateTime.UtcNow;

        /// <summary>Off: nothing is kept and errors go out without breadcrumbs.</summary>
        public bool Enabled { get; set; } = true;

        /// <summary>How many log lines to keep (0 keeps none; notes and scenes are kept either way).</summary>
        public int MaxLogLines
        {
            get { lock (_lock) return _maxLogLines; }
            set { lock (_lock) { _maxLogLines = Math.Max(0, Math.Min(100, value)); Trim(_logs, _maxLogLines); } }
        }

        /// <summary>A note from the game ("Opened shop"), with an optional category ("ui").</summary>
        public void AddNote(string message, string category = null) => Add(_notes, MaxNotes, "custom", "info", message, category);

        /// <summary>A scene finished loading.</summary>
        public void AddScene(string sceneName) => Add(_notes, MaxNotes, "scene", "info", sceneName, null);

        /// <summary>A log line: "info", "warning" or "error". Only its first line is kept, without the stack trace.</summary>
        public void AddLog(string level, string message)
        {
            int max;
            lock (_lock) max = _maxLogLines;
            if (max > 0) Add(_logs, max, "log", level, FirstLine(message), null);
        }

        public void Clear()
        {
            lock (_lock)
            {
                _logs.Clear();
                _notes.Clear();
            }
        }

        public int Count { get { lock (_lock) return _logs.Count + _notes.Count; } }

        /// <summary>
        /// Every kept breadcrumb, oldest first, timed in whole milliseconds before now, in the
        /// shape Rainbow's collector takes: { type, level, message, category?, ago_ms }.
        /// Null when there are none.
        /// </summary>
        public List<object> Snapshot()
        {
            if (!Enabled) return null;
            DateTime now = UtcNow();
            var entries = new List<Entry>();
            lock (_lock)
            {
                entries.AddRange(_logs);
                entries.AddRange(_notes);
            }
            if (entries.Count == 0) return null;

            // Stable: entries with the same time keep log-then-note order
            var ordered = new List<KeyValuePair<int, Entry>>();
            for (int i = 0; i < entries.Count; i++) ordered.Add(new KeyValuePair<int, Entry>(i, entries[i]));
            ordered.Sort((a, b) =>
            {
                int byTime = a.Value.AtUtc.CompareTo(b.Value.AtUtc);
                return byTime != 0 ? byTime : a.Key.CompareTo(b.Key);
            });

            var list = new List<object>(ordered.Count);
            foreach (var pair in ordered)
            {
                var e = pair.Value;
                long ago = (long)Math.Round(Math.Max(0, (now - e.AtUtc).TotalMilliseconds));
                var crumb = new Dictionary<string, object>
                {
                    ["type"] = e.Type,
                    ["level"] = e.Level,
                    ["message"] = e.Message,
                    ["ago_ms"] = ago,
                };
                if (e.Category != null) crumb["category"] = e.Category;
                list.Add(crumb);
            }
            return list;
        }

        private void Add(Queue<Entry> ring, int max, string type, string level, string message, string category)
        {
            if (!Enabled || string.IsNullOrEmpty(message)) return;
            message = message.Trim();
            if (message.Length == 0) return;
            if (message.Length > MaxMessageLength) message = message.Substring(0, MaxMessageLength);
            if (category != null)
            {
                category = category.Trim();
                if (category.Length == 0) category = null;
                else if (category.Length > MaxCategoryLength) category = category.Substring(0, MaxCategoryLength);
            }

            var entry = new Entry { Type = type, Level = level, Message = message, Category = category, AtUtc = UtcNow() };
            lock (_lock)
            {
                ring.Enqueue(entry);
                Trim(ring, max);
            }
        }

        private static void Trim(Queue<Entry> ring, int max)
        {
            while (ring.Count > max) ring.Dequeue();
        }

        private static string FirstLine(string message)
        {
            if (string.IsNullOrEmpty(message)) return message;
            int end = message.IndexOfAny(new[] { '\r', '\n' });
            return end >= 0 ? message.Substring(0, end) : message;
        }
    }
}
