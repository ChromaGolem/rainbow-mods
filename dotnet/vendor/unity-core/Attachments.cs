using System;
using System.Collections.Generic;
using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using RainbowAnalyticsSDK.Core;

namespace RainbowAnalyticsSDK
{
    /// <summary>
    /// An error event the SDK just queued, for code that wants to add to it, such as the
    /// Rainbow Capture package attaching a screenshot. Raised on whichever thread reported the error.
    /// </summary>
    public sealed class RAErrorReport
    {
        /// <summary>The event's id. Attach files to the error with it.</summary>
        public string EventUuid { get; internal set; }
        public RAErrorSeverity Severity { get; internal set; }
        public string Message { get; internal set; }
        public string UserId { get; internal set; }
        public string SessionId { get; internal set; }
        public string Build { get; internal set; }
        public string Platform { get; internal set; }
    }

    /// <summary>A screenshot or short clip to attach to an error event (see <see cref="RainbowAnalytics.UploadAttachment"/>).</summary>
    public sealed class RAAttachment
    {
        /// <summary>The error event's <see cref="RAErrorReport.EventUuid"/>.</summary>
        public string EventUuid;
        /// <summary>
        /// Content type of a gameplay replay: the seconds before an error as JPEG frames in one file
        /// (the Rainbow Capture package records and writes these).
        /// </summary>
        public const string ReplayContentType = "application/vnd.rainbow.replay";

        /// <summary>The file: a PNG, JPEG or WebP screenshot up to 2 MB, an MP4 or WebM clip up to 20 MB, or a replay up to 12 MB.</summary>
        public byte[] Bytes;
        /// <summary>image/jpeg, image/png, image/webp, video/mp4, video/webm or <see cref="ReplayContentType"/>.</summary>
        public string ContentType = "image/jpeg";
        public int Width;
        public int Height;
        /// <summary>Seconds, for clips and replays (at most 30).</summary>
        public float Duration;
        /// <summary>Optional text shown with the file, such as a player's bug report (up to 1,000 characters).</summary>
        public string Note;
    }

    /// <summary>How an attachment upload ended.</summary>
    public enum RAAttachmentResult
    {
        /// <summary>Stored, and shown on the error's page.</summary>
        Uploaded = 0,
        /// <summary>The game doesn't take screenshots: its switch in Rainbow's game settings is off.</summary>
        Off = 1,
        /// <summary>This session already sent as many as Rainbow allows.</summary>
        SessionLimit = 2,
        /// <summary>The studio used this month's upload allowance.</summary>
        MonthlyLimit = 3,
        /// <summary>Rainbow refused the file (wrong type, too big, bad keys...). The log says why.</summary>
        Rejected = 4,
        /// <summary>No connection or a server problem. Not retried.</summary>
        Failed = 5,
        /// <summary>The SDK isn't running or sending (not initialized, no consent, or events switched off).</summary>
        NotSending = 6
    }
}

namespace RainbowAnalyticsSDK.Core
{
    /// <summary>PUTs bytes to a signed storage link (UnityWebRequest in Unity).</summary>
    internal interface IUploader
    {
        void Put(string url, byte[] body, IDictionary<string, string> headers, Action<long, string> done);
    }

    /// <summary>
    /// Uploads a file for an error event in three calls: describe it (POST /v2/{game_key}/attachments,
    /// signed like events), PUT the bytes straight to the storage link Rainbow answers with, then
    /// POST .../attachments/{id}/complete. The error event and its file meet by event_uuid, so the
    /// order they arrive in doesn't matter.
    /// </summary>
    internal sealed class AttachmentUploader
    {
        public const int MaxScreenshotBytes = 2 * 1024 * 1024;
        public const int MaxClipBytes = 20 * 1024 * 1024;
        public const int MaxReplayBytes = 12 * 1024 * 1024;
        public const int MaxNoteLength = 1000;

        private readonly RainbowClient _client;
        private readonly IUploader _uploader;
        private readonly ILog _log;

        public AttachmentUploader(RainbowClient client, IUploader uploader, ILog log)
        {
            _client = client;
            _uploader = uploader;
            _log = log;
        }

        public void Upload(RAAttachment attachment, Action<RAAttachmentResult> done)
        {
            done = done ?? (_ => { });
            string problem = Problem(attachment);
            if (problem != null)
            {
                _log.Warning("[RainbowAnalytics] Attachment not sent: " + problem);
                done(RAAttachmentResult.Rejected);
                return;
            }
            if (!_client.SubmissionEnabled) { done(RAAttachmentResult.NotSending); return; }
            if (_client.AttachmentsEnabled == false) { done(RAAttachmentResult.Off); return; }

            bool replay = attachment.ContentType == RAAttachment.ReplayContentType;
            bool video = replay || attachment.ContentType.StartsWith("video/", StringComparison.Ordinal);
            var description = new Dictionary<string, object>
            {
                ["event_uuid"] = attachment.EventUuid,
                ["kind"] = replay ? "replay" : video ? "video" : "screenshot",
                ["content_type"] = attachment.ContentType,
                ["byte_size"] = (long)attachment.Bytes.Length,
                ["checksum"] = Md5(attachment.Bytes),
                ["user_id"] = _client.UserId,
                ["session_id"] = _client.SessionId,
                ["build"] = _client.CurrentBuild,
                ["platform"] = _client.Platform,
            };
            if (attachment.Width > 0 && attachment.Height > 0)
            {
                description["width"] = (long)attachment.Width;
                description["height"] = (long)attachment.Height;
            }
            if (video && attachment.Duration > 0) description["duration"] = (double)attachment.Duration;
            if (!string.IsNullOrEmpty(attachment.Note))
                description["note"] = attachment.Note.Length > MaxNoteLength ? attachment.Note.Substring(0, MaxNoteLength) : attachment.Note;

            Post(_client.AttachmentsUrl, Json.Write(description), (code, text) =>
            {
                var answer = Json.Read(text) as Dictionary<string, object>;
                if (code != 201 || answer == null) { done(Refusal(code, answer, text)); return; }

                string id = answer.TryGetValue("id", out object i) ? i as string : null;
                var upload = answer.TryGetValue("upload", out object u) ? u as Dictionary<string, object> : null;
                string url = upload != null && upload.TryGetValue("url", out object l) ? l as string : null;
                if (id == null || url == null) { done(RAAttachmentResult.Failed); return; }

                var headers = new Dictionary<string, string>();
                if (upload.TryGetValue("headers", out object h) && h is Dictionary<string, object> given)
                    foreach (var pair in given) headers[pair.Key] = Convert.ToString(pair.Value, CultureInfo.InvariantCulture);

                _uploader.Put(url, attachment.Bytes, headers, (putCode, putText) =>
                {
                    if (putCode < 200 || putCode >= 300)
                    {
                        _log.Verbose("[RainbowAnalytics] Attachment upload failed (" + putCode + ").");
                        done(RAAttachmentResult.Failed);
                        return;
                    }
                    Post(_client.AttachmentsUrl + "/" + Uri.EscapeDataString(id) + "/complete", "{}", (doneCode, doneText) =>
                    {
                        if (doneCode == 200)
                        {
                            _log.Verbose("[RainbowAnalytics] Attached " + description["kind"] + " " + id + " to error " + attachment.EventUuid + ".");
                            done(RAAttachmentResult.Uploaded);
                        }
                        else done(Refusal(doneCode, Json.Read(doneText) as Dictionary<string, object>, doneText));
                    });
                });
            });
        }

        private void Post(string url, string json, Action<long, string> done)
        {
            byte[] body = Encoding.UTF8.GetBytes(json);
            _client.Transport.Post(url, body, _client.Sign(body), done);
        }

        private RAAttachmentResult Refusal(long code, Dictionary<string, object> answer, string text)
        {
            string reason = answer != null && answer.TryGetValue("reason", out object r) ? r as string : null;
            switch (reason)
            {
                case "attachments_off":
                    _client.AttachmentsEnabled = false;
                    return RAAttachmentResult.Off;
                case "not_collecting":
                    return RAAttachmentResult.Off;
                case "session_limit":
                    return RAAttachmentResult.SessionLimit;
                case "monthly_limit":
                    return RAAttachmentResult.MonthlyLimit;
            }
            if (code == 0 || code >= 500) return RAAttachmentResult.Failed;
            _log.Warning("[RainbowAnalytics] Rainbow refused an attachment (" + code + "): " + (text ?? "").Substring(0, Math.Min((text ?? "").Length, 500)));
            return RAAttachmentResult.Rejected;
        }

        // Checked here too so a mistake shows in the log at once, not as a 400 later
        internal static string Problem(RAAttachment a)
        {
            if (a == null || a.Bytes == null || a.Bytes.Length == 0) return "the file is empty";
            if (string.IsNullOrEmpty(a.EventUuid)) return "it needs the error event's EventUuid";
            switch (a.ContentType)
            {
                case "image/jpeg": case "image/png": case "image/webp":
                    return a.Bytes.Length > MaxScreenshotBytes ? "screenshots can be up to 2 MB" : null;
                case "video/mp4": case "video/webm":
                    if (a.Bytes.Length > MaxClipBytes) return "clips can be up to 20 MB";
                    return a.Duration > 30 ? "clips can be up to 30 seconds" : null;
                case RAAttachment.ReplayContentType:
                    if (a.Bytes.Length > MaxReplayBytes) return "replays can be up to 12 MB";
                    return a.Duration > 30 ? "replays can be up to 30 seconds" : null;
                default:
                    return "ContentType must be image/jpeg, image/png, image/webp, video/mp4, video/webm or " + RAAttachment.ReplayContentType;
            }
        }

        internal static string Md5(byte[] bytes)
        {
            using (var md5 = MD5.Create()) return Convert.ToBase64String(md5.ComputeHash(bytes));
        }
    }
}
