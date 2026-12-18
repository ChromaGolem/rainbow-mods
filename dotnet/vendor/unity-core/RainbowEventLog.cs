using System;
using System.Collections.Generic;

namespace RainbowAnalyticsSDK.Core
{
    internal enum EventLogStatus { Waiting, Sent, Rejected, Refused }

    /// <summary>One line in the editor's Event Viewer.</summary>
    internal sealed class EventLogEntry
    {
        public DateTime Time;
        public string Category = "";
        /// <summary>The event id or name ("boss:killed", "levelup_choice"), or the category for events without one.</summary>
        public string Label = "";
        /// <summary>The event as sent, or null for a call that never became an event.</summary>
        public string Json;
        public string Uuid;
        public EventLogStatus Status;
        /// <summary>Why it was rejected or refused; empty otherwise.</summary>
        public string Detail = "";
    }

    /// <summary>
    /// The newest events the client queued while playing in the editor, and what became of each:
    /// waiting, sent, rejected by Rainbow, or refused before sending. Feeds Window ▸ Rainbow
    /// Analytics ▸ Event Viewer. Safe to call from any thread.
    /// </summary>
    internal sealed class RainbowEventLog : IClientObserver
    {
        public const int MaxEntries = 500;

        /// <summary>The log the SDK writes to in the editor. Survives from one Play session to the next until cleared.</summary>
        public static readonly RainbowEventLog Shared = new RainbowEventLog();

        private readonly object _lock = new object();
        private readonly List<EventLogEntry> _entries = new List<EventLogEntry>();
        private readonly Dictionary<string, EventLogEntry> _byUuid = new Dictionary<string, EventLogEntry>();
        private int _version;
        private long _lastCode = -1;

        internal Func<DateTime> Now = () => DateTime.Now;

        /// <summary>Changes whenever the log does, so a window knows when to redraw.</summary>
        public int Version { get { lock (_lock) return _version; } }

        /// <summary>The status of the last answer from Rainbow (200, 401, 0 for no connection), or -1 before any.</summary>
        public long LastAnswerCode { get { lock (_lock) return _lastCode; } }

        /// <summary>A copy of the entries, oldest first.</summary>
        public List<EventLogEntry> Snapshot()
        {
            lock (_lock) return new List<EventLogEntry>(_entries);
        }

        public void Clear()
        {
            lock (_lock)
            {
                _entries.Clear();
                _byUuid.Clear();
                _lastCode = -1;
                _version++;
            }
        }

        public void Queued(string json)
        {
            var e = Core.Json.Read(json) as Dictionary<string, object>;
            var entry = new EventLogEntry { Time = Now(), Json = json, Status = EventLogStatus.Waiting };
            if (e != null)
            {
                entry.Category = Text(e, "category");
                entry.Uuid = Text(e, "event_uuid");
                entry.Label = Text(e, "event_id");
                if (entry.Label.Length == 0) entry.Label = entry.Category == "error" ? FirstLine(Text(e, "message")) : entry.Category;
            }
            Add(entry);
        }

        public void Refused(string reason)
        {
            Add(new EventLogEntry { Time = Now(), Category = "not sent", Label = FirstLine(reason), Status = EventLogStatus.Refused, Detail = reason ?? "" });
        }

        public void Answered(IList<string> batch, long code, string body)
        {
            lock (_lock)
            {
                _lastCode = code;
                _version++;
                // Offline or a server error: the batch stays queued, so its entries keep waiting
                if (code != 200 && code != 400 && code != 401 && code != 413) return;

                var rejected = code == 400 ? RejectedByIndex(body) : null;
                for (int i = 0; i < batch.Count; i++)
                {
                    var e = Core.Json.Read(batch[i]) as Dictionary<string, object>;
                    EventLogEntry entry;
                    if (e == null || !_byUuid.TryGetValue(Text(e, "event_uuid"), out entry)) continue;

                    string why;
                    if (code == 200 || (code == 400 && rejected != null && !rejected.TryGetValue(i, out why)))
                    {
                        entry.Status = EventLogStatus.Sent;
                        continue;
                    }
                    entry.Status = EventLogStatus.Rejected;
                    if (code == 401) entry.Detail = "Rainbow doesn't recognise the game key or secret key.";
                    else if (code == 413) entry.Detail = "The batch was too large.";
                    else entry.Detail = rejected != null && rejected.TryGetValue(i, out why) ? why : "Rainbow rejected the batch.";
                }
            }
        }

        private void Add(EventLogEntry entry)
        {
            lock (_lock)
            {
                if (_entries.Count >= MaxEntries)
                {
                    var oldest = _entries[0];
                    _entries.RemoveAt(0);
                    if (oldest.Uuid != null) _byUuid.Remove(oldest.Uuid);
                }
                _entries.Add(entry);
                if (!string.IsNullOrEmpty(entry.Uuid)) _byUuid[entry.Uuid] = entry;
                _version++;
            }
        }

        // A 400's body lists the events it didn't store: [{"index": 2, "errors": ["..."], "event": {...}}]
        private static Dictionary<int, string> RejectedByIndex(string body)
        {
            var list = Core.Json.Read(body) as List<object>;
            if (list == null) return null;
            var result = new Dictionary<int, string>();
            foreach (object item in list)
            {
                var row = item as Dictionary<string, object>;
                object index;
                if (row == null || !row.TryGetValue("index", out index) || !(index is long)) continue;
                var reasons = new List<string>();
                object errors;
                if (row.TryGetValue("errors", out errors) && errors is List<object>)
                    foreach (object error in (List<object>)errors) reasons.Add(Convert.ToString(error));
                result[(int)(long)index] = reasons.Count > 0 ? string.Join("; ", reasons.ToArray()) : "Rainbow rejected this event.";
            }
            return result;
        }

        private static string Text(Dictionary<string, object> e, string key)
        {
            object value;
            return e.TryGetValue(key, out value) && value is string ? (string)value : "";
        }

        private static string FirstLine(string text)
        {
            if (string.IsNullOrEmpty(text)) return "";
            int end = text.IndexOf('\n');
            if (end >= 0) text = text.Substring(0, end);
            return text.Length > 120 ? text.Substring(0, 120) : text;
        }
    }
}
