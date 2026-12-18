using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Text;

namespace RainbowAnalyticsSDK.Core
{
    /// <summary>One of the platform's own crash files, sent beside the crash's error event.</summary>
    internal sealed class CrashFile
    {
        /// <summary>
        /// Rainbow's name for the format: android_tombstone, android_anr, apple_crash_report,
        /// macos_ips, windows_minidump or unity_error_log.
        /// </summary>
        public string Format;
        public byte[] Bytes;
    }

    /// <summary>What the platform recorded about how the crashed session ended.</summary>
    internal sealed class PlatformExit
    {
        /// <summary>The platform says the game wasn't crashing (the player swiped it away, it quit itself, it was updated).</summary>
        public bool NotACrash;
        /// <summary>A better kind than the SDK's guess (crash, app_hang or out_of_memory), or null.</summary>
        public string Kind;
        public readonly List<CrashFile> Files = new List<CrashFile>();
    }

    /// <summary>Finds the platform's record of a crash between two Unix times (seconds).</summary>
    internal interface IPlatformCrashes
    {
        PlatformExit Find(long startSeconds, long lastSeconds);
    }

    /// <summary>
    /// Android's ApplicationExitInfo reasons (Android 11+), read in the Unity layer and
    /// interpreted here so the rules can be tested without a device.
    /// </summary>
    internal static class AndroidExitReasons
    {
        public const int ExitSelf = 1, Signaled = 2, LowMemory = 3, Crash = 4, CrashNative = 5, Anr = 6, InitializationFailure = 7,
            PermissionChange = 8, ExcessiveResourceUsage = 9, UserRequested = 10, UserStopped = 11, DependencyDied = 12, Other = 13,
            Freezer = 14, PackageStateChange = 15, PackageUpdated = 16;

        /// <summary>
        /// The exit, or null when the reason doesn't change anything. trace is the bytes of
        /// getTraceInputStream (a tombstone protobuf for native crashes on Android 12+, a thread
        /// dump for ANRs), or null.
        /// </summary>
        public static PlatformExit Interpret(int reason, byte[] trace)
        {
            var exit = new PlatformExit();
            switch (reason)
            {
                case ExitSelf: case UserRequested: case UserStopped: case PackageUpdated: case PackageStateChange: case PermissionChange:
                    exit.NotACrash = true;
                    return exit;
                case LowMemory:
                    exit.Kind = CrashReport.OutOfMemory;
                    return exit;
                case Anr:
                    exit.Kind = CrashReport.AppHang;
                    if (Fits(trace)) exit.Files.Add(new CrashFile { Format = "android_anr", Bytes = trace });
                    return exit;
                case CrashNative:
                    exit.Kind = CrashReport.Crash;
                    if (Fits(trace)) exit.Files.Add(new CrashFile { Format = LooksLikeText(trace) ? "android_tombstone_text" : "android_tombstone", Bytes = trace });
                    return exit;
                case Crash: case ExcessiveResourceUsage: case InitializationFailure:
                    exit.Kind = CrashReport.Crash;
                    return exit;
                default:
                    return null;
            }
        }

        internal static bool Fits(byte[] bytes) => bytes != null && bytes.Length > 0 && bytes.Length <= CrashReportUploader.MaxBytes;

        // Android 11 hands out text tombstones; 12 and newer a protobuf
        private static bool LooksLikeText(byte[] bytes)
        {
            int n = Math.Min(bytes.Length, 64);
            for (int i = 0; i < n; i++)
            {
                byte b = bytes[i];
                if (b < 9 || (b > 13 && b < 32)) return false;
            }
            return true;
        }
    }

    /// <summary>
    /// The crash files desktop players leave behind:
    /// <list type="bullet">
    /// <item>Windows: Unity's crash handler writes %TEMP%\Company\Product\Crashes\Crash_*\crash.dmp and error.log.</item>
    /// <item>macOS: the system writes ~/Library/Logs/DiagnosticReports/Process-date.ips.</item>
    /// </list>
    /// Only files written while the crashed session ran (or shortly after its last sign of life) count.
    /// </summary>
    internal sealed class DesktopCrashFiles : IPlatformCrashes
    {
        /// <summary>A crash file this long after the last sign of life still belongs to it (a freeze can last a while before the player kills it).</summary>
        public const long AfterSeconds = 15 * 60;
        public const long BeforeSeconds = 10;

        private readonly string _unityCrashes;
        private readonly string _macReports;
        private readonly string[] _processNames;

        public DesktopCrashFiles(string unityCrashesDirectory, string macReportsDirectory, params string[] processNames)
        {
            _unityCrashes = unityCrashesDirectory;
            _macReports = macReportsDirectory;
            _processNames = processNames ?? new string[0];
        }

        public PlatformExit Find(long startSeconds, long lastSeconds)
        {
            var exit = new PlatformExit();
            DateTime from = FromUnix(startSeconds - BeforeSeconds), to = FromUnix(lastSeconds + AfterSeconds);

            string folder = Newest(Directories(_unityCrashes, "Crash_*"), from, to);
            if (folder != null)
            {
                Add(exit, "windows_minidump", Path.Combine(folder, "crash.dmp"));
                Add(exit, "unity_error_log", Path.Combine(folder, "error.log"));
            }

            var reports = new List<string>();
            foreach (string name in _processNames)
                if (!string.IsNullOrEmpty(name)) reports.AddRange(Files(_macReports, name + "-*.ips"));
            string ips = Newest(reports, from, to);
            if (ips != null) Add(exit, "macos_ips", ips);

            return exit.Files.Count > 0 ? exit : null;
        }

        private static void Add(PlatformExit exit, string format, string path)
        {
            try
            {
                var info = new FileInfo(path);
                if (!info.Exists || info.Length == 0 || info.Length > CrashReportUploader.MaxBytes) return;
                exit.Files.Add(new CrashFile { Format = format, Bytes = File.ReadAllBytes(path) });
            }
            catch (Exception) { /* locked, gone or not ours to read: send what we can */ }
        }

        private static string Newest(IEnumerable<string> paths, DateTime from, DateTime to)
        {
            string newest = null;
            DateTime newestTime = DateTime.MinValue;
            foreach (string path in paths)
            {
                DateTime written;
                try { written = Directory.Exists(path) ? Directory.GetLastWriteTimeUtc(path) : File.GetLastWriteTimeUtc(path); }
                catch (Exception) { continue; }
                if (written < from || written > to || written <= newestTime) continue;
                newest = path;
                newestTime = written;
            }
            return newest;
        }

        private static IEnumerable<string> Directories(string root, string pattern)
        {
            try { return string.IsNullOrEmpty(root) || !Directory.Exists(root) ? new string[0] : Directory.GetDirectories(root, pattern); }
            catch (Exception) { return new string[0]; }
        }

        private static IEnumerable<string> Files(string root, string pattern)
        {
            try { return string.IsNullOrEmpty(root) || !Directory.Exists(root) ? new string[0] : Directory.GetFiles(root, pattern); }
            catch (Exception) { return new string[0]; }
        }

        private static DateTime FromUnix(long seconds) => DateTimeOffset.FromUnixTimeSeconds(Math.Max(0, seconds)).UtcDateTime;
    }

    /// <summary>
    /// Sends one crash file beside its crash event, like attachments: describe it
    /// (POST /v2/{game_key}/crash_reports, signed), PUT the bytes to the storage link Rainbow
    /// answers with, then POST .../crash_reports/{id}/complete. Rainbow reads the file and
    /// regroups the crash by where it happened.
    /// </summary>
    internal sealed class CrashReportUploader
    {
        public const int MaxBytes = 8 * 1024 * 1024;

        private readonly RainbowClient _client;
        private readonly IUploader _uploader;
        private readonly ILog _log;

        public CrashReportUploader(RainbowClient client, IUploader uploader, ILog log)
        {
            _client = client;
            _uploader = uploader;
            _log = log;
        }

        /// <summary>Uploads a crash's files one after another; done gets how many arrived.</summary>
        public void UploadAll(string eventUuid, IList<CrashFile> files, string sessionId, string build, Action<int> done = null)
        {
            UploadFrom(0, 0, eventUuid, files, sessionId, build, done ?? (_ => { }));
        }

        private void UploadFrom(int index, int sent, string eventUuid, IList<CrashFile> files, string sessionId, string build, Action<int> done)
        {
            if (files == null || index >= files.Count) { done(sent); return; }
            Upload(eventUuid, files[index], sessionId, build, ok =>
            {
                // Off or over a limit: the next file would be refused too
                if (ok == false) { done(sent); return; }
                UploadFrom(index + 1, sent + (ok == true ? 1 : 0), eventUuid, files, sessionId, build, done);
            });
        }

        /// <summary>done(true) uploaded, done(null) skipped or failed on its own, done(false) refused for the rest of the session.</summary>
        public void Upload(string eventUuid, CrashFile file, string sessionId, string build, Action<bool?> done)
        {
            if (file?.Bytes == null || file.Bytes.Length == 0 || file.Bytes.Length > MaxBytes || string.IsNullOrEmpty(eventUuid)) { done(null); return; }
            if (!_client.SubmissionEnabled || _client.CrashReportsEnabled == false) { done(false); return; }

            var description = new Dictionary<string, object>
            {
                ["event_uuid"] = eventUuid,
                ["format"] = file.Format,
                ["byte_size"] = (long)file.Bytes.Length,
                ["checksum"] = AttachmentUploader.Md5(file.Bytes),
                ["user_id"] = _client.UserId,
                ["session_id"] = sessionId,
                ["build"] = build,
                ["platform"] = _client.Platform,
            };
            Post(_client.CrashReportsUrl, Json.Write(description), (code, text) =>
            {
                var answer = Json.Read(text) as Dictionary<string, object>;
                if (code != 201 || answer == null) { done(Refused(code, answer, text)); return; }

                string id = answer.TryGetValue("id", out object i) ? i as string : null;
                var upload = answer.TryGetValue("upload", out object u) ? u as Dictionary<string, object> : null;
                string url = upload != null && upload.TryGetValue("url", out object l) ? l as string : null;
                if (id == null || url == null) { done(null); return; }

                var headers = new Dictionary<string, string>();
                if (upload.TryGetValue("headers", out object h) && h is Dictionary<string, object> given)
                    foreach (var pair in given) headers[pair.Key] = Convert.ToString(pair.Value, CultureInfo.InvariantCulture);

                _uploader.Put(url, file.Bytes, headers, (putCode, _) =>
                {
                    if (putCode < 200 || putCode >= 300)
                    {
                        _log.Verbose("[RainbowAnalytics] Crash report upload failed (" + putCode + ").");
                        done(null);
                        return;
                    }
                    Post(_client.CrashReportsUrl + "/" + Uri.EscapeDataString(id) + "/complete", "{}", (doneCode, doneText) =>
                    {
                        if (doneCode == 200)
                        {
                            _log.Verbose("[RainbowAnalytics] Sent the " + file.Format + " for crash " + eventUuid + ".");
                            done(true);
                        }
                        else done(Refused(doneCode, Json.Read(doneText) as Dictionary<string, object>, doneText));
                    });
                });
            });
        }

        private void Post(string url, string json, Action<long, string> done)
        {
            byte[] body = Encoding.UTF8.GetBytes(json);
            _client.Transport.Post(url, body, _client.Sign(body), done);
        }

        private bool? Refused(long code, Dictionary<string, object> answer, string text)
        {
            string reason = answer != null && answer.TryGetValue("reason", out object r) ? r as string : null;
            switch (reason)
            {
                case "crash_reports_off":
                    _client.CrashReportsEnabled = false;
                    return false;
                case "not_collecting": case "monthly_limit": case "crash_limit":
                    return false;
            }
            // An older server without the endpoint: stop quietly
            if (code == 404 && answer == null) return false;
            if (code != 0 && code < 500)
                _log.Warning("[RainbowAnalytics] Rainbow refused a crash report (" + code + "): " + (text ?? "").Substring(0, Math.Min((text ?? "").Length, 500)));
            return null;
        }
    }
}
