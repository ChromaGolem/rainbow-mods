using System;
using System.IO;
using System.Net;
using System.Text;
using System.Threading;
using RainbowAnalyticsSDK.Core;
using RainbowAnalyticsSDK.Internal;

namespace RainbowAnalytics.Mods
{
    /// <summary>
    /// Sends with HttpWebRequest (System.dll), which every Unity game ships. HttpClient lives in
    /// System.Net.Http.dll, which many Unity games strip from their Managed folder. Requests run on
    /// pool threads; answers are handed to the core's own thread through <see cref="GameThreadQueue"/>.
    /// </summary>
    internal sealed class WebRequestTransport : ITransport
    {
        internal const int TimeoutMs = 15000;
        private readonly GameThreadQueue _answers;

        public WebRequestTransport(GameThreadQueue answers) { _answers = answers; }

        public void Post(string url, byte[] body, string authorization, Action<long, string> done)
        {
            ThreadPool.QueueUserWorkItem(_ =>
            {
                long code = Send(url, body, authorization, TimeoutMs, out string text);
                _answers.Post(() => done(code, text));
            });
        }

        public bool TrySendBlocking(string url, byte[] body, string authorization, int timeoutMs, out long code)
        {
            code = 0;
            if (timeoutMs <= 0) return false;
            code = Send(url, body, authorization, timeoutMs, out _);
            return code != 0;
        }

        /// <summary>The HTTP status, or 0 when there was no answer (offline, DNS, timeout).</summary>
        internal static long Send(string url, byte[] body, string authorization, int timeoutMs, out string text)
        {
            text = null;
            try
            {
                var request = (HttpWebRequest)WebRequest.Create(url);
                request.Method = "POST";
                request.ContentType = "application/json";
                request.UserAgent = "RainbowAnalytics-mods/" + RainbowAnalyticsSDK.RainbowAnalyticsInfo.Version;
                request.Timeout = timeoutMs;
                request.ReadWriteTimeout = timeoutMs;
                request.KeepAlive = true;
                // Players behind a proxy reach the network through the system's settings, like the game does
                if (!string.IsNullOrEmpty(authorization)) request.Headers["Authorization"] = authorization;
                body = body ?? new byte[0];
                request.ContentLength = body.Length;
                using (var stream = request.GetRequestStream()) stream.Write(body, 0, body.Length);
                using (var response = (HttpWebResponse)request.GetResponse())
                {
                    text = Read(response);
                    return (long)response.StatusCode;
                }
            }
            catch (WebException e) when (e.Response is HttpWebResponse response)
            {
                using (response)
                {
                    text = Read(response);
                    return (long)response.StatusCode;
                }
            }
            catch (Exception)
            {
                return 0;
            }
        }

        private static string Read(HttpWebResponse response)
        {
            try
            {
                using (var reader = new StreamReader(response.GetResponseStream(), Encoding.UTF8))
                    return reader.ReadToEnd();
            }
            catch (Exception) { return null; }
        }
    }
}
