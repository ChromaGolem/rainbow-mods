using System;
using System.Collections.Generic;

namespace RainbowAnalyticsSDK.Core
{
    /// <summary>
    /// Turns the marker of a session that never quit into the error event Rainbow shows as a
    /// crash: severity critical, a message that groups the same kind of crash in the same scene
    /// together, and a "crash" object Rainbow's collector reads:
    ///
    /// <code>{ kind, detected, state, scene?, session_seconds, memory_mb?, system_memory_mb?, low_memory, hang_seconds? }</code>
    ///
    /// kind is "crash", "app_hang" (the main thread had stopped answering when the game was
    /// closed) or "out_of_memory" (the system warned about memory shortly before).
    /// </summary>
    internal sealed class CrashReport
    {
        /// <summary>A low-memory warning this close to the last sign of life makes it an out-of-memory crash.</summary>
        public const long LowMemoryWindowSeconds = 60;
        /// <summary>A freeze must have still been going within this long of the last sign of life.</summary>
        public const long FreezeWindowSeconds = 60;

        public const string Crash = "crash";
        public const string AppHang = "app_hang";
        public const string OutOfMemory = "out_of_memory";

        public string Kind;
        public string Message;
        public Dictionary<string, object> Fields;
        public List<object> Breadcrumbs;
        /// <summary>Unix seconds of the last sign of life: when the event is dated.</summary>
        public long AtSeconds;

        /// <summary>
        /// The crash report for an unfinished session, or null when it doesn't look like a crash:
        /// the game was in the background (phones close those to free memory), or the marker was
        /// written by an older SDK that didn't record its state.
        /// </summary>
        public static CrashReport FromOpenSession(Dictionary<string, object> open, long start, long last, CrashWatch.Leftovers leftovers, DeviceInfo device)
        {
            if (!(open.TryGetValue("state", out object state) && (string)state == "foreground")) return null;

            string scene = open.TryGetValue("scene", out object s) ? s as string : null;
            long lowMemory = Long(open, "low_memory");
            long memoryMb = Long(open, "memory_mb");
            long lastMs = last * 1000;

            var report = new CrashReport { Kind = Crash };
            var fields = new Dictionary<string, object>
            {
                ["detected"] = "next_launch",
                ["state"] = "foreground",
                ["session_seconds"] = Math.Max(0L, last - start),
                ["low_memory"] = lowMemory > 0,
            };

            if (leftovers != null && leftovers.Froze && leftovers.FrozenAtMs >= lastMs - FreezeWindowSeconds * 1000)
            {
                report.Kind = AppHang;
                fields["hang_seconds"] = Math.Round((leftovers.FrozenAtMs - leftovers.FrozenSinceMs) / 1000d, 1);
                // The watchdog saw the game alive later than the last save did
                lastMs = Math.Max(lastMs, leftovers.FrozenSinceMs);
            }
            else if (lowMemory > 0 && lowMemory >= last - LowMemoryWindowSeconds)
            {
                report.Kind = OutOfMemory;
            }

            fields["kind"] = report.Kind;
            if (!string.IsNullOrEmpty(scene)) fields["scene"] = scene;
            if (memoryMb > 0) fields["memory_mb"] = memoryMb;
            if (device != null && device.SystemMemoryMb > 0) fields["system_memory_mb"] = device.SystemMemoryMb;
            report.Fields = fields;
            report.Message = MessageFor(report.Kind, scene);
            report.AtSeconds = lastMs / 1000;
            report.Breadcrumbs = Retimed(leftovers, lastMs);
            return report;
        }

        /// <summary>The platform knew better what ended the session (an ANR, the system taking memory).</summary>
        public void ChangeKind(string kind)
        {
            if (kind == null || kind == Kind) return;
            Kind = kind;
            Fields["kind"] = kind;
            if (kind != AppHang) Fields.Remove("hang_seconds");
            Message = MessageFor(kind, Fields.TryGetValue("scene", out object scene) ? scene as string : null);
        }

        /// <summary>
        /// The first line names the kind of crash and the second the scene, so Rainbow groups the
        /// same kind of crash in the same scene together. Nothing that changes between players
        /// (times, memory) goes in the message.
        /// </summary>
        public static string MessageFor(string kind, string scene)
        {
            string title;
            switch (kind)
            {
                case AppHang: title = "Froze: the game stopped responding and was closed"; break;
                case OutOfMemory: title = "Out of memory: the game closed after a low-memory warning"; break;
                default: title = "Crash: the game closed unexpectedly"; break;
            }
            return string.IsNullOrEmpty(scene) ? title : title + "\nin scene " + scene;
        }

        // Saved breadcrumbs are timed before the moment they were saved; the crash event is timed
        // at the last sign of life, so shift them to count back from there
        private static List<object> Retimed(CrashWatch.Leftovers leftovers, long crashMs)
        {
            if (leftovers?.Breadcrumbs == null || leftovers.Breadcrumbs.Count == 0) return null;
            // Usually saved before the crash; a freeze saves them after the last frame, so the shift can be negative
            long shift = crashMs - leftovers.BreadcrumbsSavedMs;
            var list = new List<object>(leftovers.Breadcrumbs.Count);
            foreach (object item in leftovers.Breadcrumbs)
            {
                if (!(item is Dictionary<string, object> crumb)) continue;
                var copy = new Dictionary<string, object>(crumb);
                copy["ago_ms"] = Math.Max(0L, Long(crumb, "ago_ms") + shift);
                list.Add(copy);
            }
            return list.Count > 0 ? list : null;
        }

        private static long Long(Dictionary<string, object> values, string key)
        {
            if (!values.TryGetValue(key, out object value)) return 0;
            if (value is long l) return l;
            if (value is double d) return (long)d;
            return 0;
        }
    }
}
