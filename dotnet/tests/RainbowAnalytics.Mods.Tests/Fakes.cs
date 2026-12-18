using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Sockets;
using System.Reflection;
using System.Security.Cryptography;
using System.Text;
using System.Threading;
using RainbowAnalyticsSDK.Core;

namespace RainbowAnalytics.Mods.Tests
{
    /// <summary>A local stand-in for Rainbow's collector with the mod-key rules: rbm_ keys, optional HMAC under the key, rate limits.</summary>
    internal sealed class FakeCollector : IDisposable
    {
        public const string KeyA = "rbm_0123456789abcdef0123456789abcdef";
        public const string KeyB = "rbm_fedcba9876543210fedcba9876543210";

        private readonly HttpListener _listener = new HttpListener();
        private readonly Thread _thread;
        public readonly ConcurrentQueue<(string Key, Dictionary<string, object> Event)> Events = new ConcurrentQueue<(string, Dictionary<string, object>)>();
        public int BadSignatures, Posts;
        /// <summary>Answer event posts with a rate limit (200 + rate_limited) instead of storing them.</summary>
        public volatile bool RateLimit;
        public string Host { get; }

        public FakeCollector()
        {
            var probe = new TcpListener(IPAddress.Loopback, 0);
            probe.Start();
            int port = ((IPEndPoint)probe.LocalEndpoint).Port;
            probe.Stop();
            Host = "http://127.0.0.1:" + port;
            _listener.Prefixes.Add(Host + "/");
            _listener.Start();
            _thread = new Thread(Serve) { IsBackground = true };
            _thread.Start();
        }

        public List<Dictionary<string, object>> For(string key, string category = null) =>
            Events.Where(e => e.Key == key && (category == null || (e.Event.TryGetValue("category", out var c) && (string)c == category)))
                  .Select(e => e.Event).ToList();

        private void Serve()
        {
            while (_listener.IsListening)
            {
                HttpListenerContext context;
                try { context = _listener.GetContext(); }
                catch (Exception) { return; }
                try { Handle(context); }
                catch (Exception) { try { context.Response.Abort(); } catch (Exception) { } }
            }
        }

        private void Handle(HttpListenerContext context)
        {
            byte[] body;
            using (var memory = new MemoryStream())
            {
                context.Request.InputStream.CopyTo(memory);
                body = memory.ToArray();
            }
            var parts = context.Request.Url.AbsolutePath.Trim('/').Split('/');
            string key = parts.Length > 1 ? parts[1] : "";
            string answer = "{}";
            string given = context.Request.Headers["Authorization"];
            string expected;
            using (var hmac = new HMACSHA256(Encoding.UTF8.GetBytes(key))) expected = Convert.ToBase64String(hmac.ComputeHash(body));
            if (!key.StartsWith("rbm_", StringComparison.Ordinal) || (!string.IsNullOrEmpty(given) && given != expected))
            {
                Interlocked.Increment(ref BadSignatures);
                context.Response.StatusCode = 401;
            }
            else if (parts.Length == 3 && parts[2] == "events")
            {
                Interlocked.Increment(ref Posts);
                if (RateLimit)
                {
                    context.Response.AddHeader("Retry-After", "120");
                    answer = "{\"rate_limited\": true, \"retry_after\": 120, \"dropped\": 3}";
                }
                else if (Json.Read(Encoding.UTF8.GetString(body)) is List<object> batch)
                {
                    foreach (var e in batch.OfType<Dictionary<string, object>>()) Events.Enqueue((key, e));
                }
            }
            else if (parts.Length == 3 && parts[2] == "init") answer = "{\"server_ts\": " + DateTimeOffset.UtcNow.ToUnixTimeSeconds() + "}";
            else context.Response.StatusCode = 404;
            byte[] bytes = Encoding.UTF8.GetBytes(answer);
            context.Response.ContentType = "application/json";
            context.Response.OutputStream.Write(bytes, 0, bytes.Length);
            context.Response.Close();
        }

        public void Dispose()
        {
            try { _listener.Stop(); _listener.Close(); } catch (Exception) { }
        }
    }

    /// <summary>A loader that knows two mods: the test assembly ("Mod A") and FakeModB.</summary>
    internal sealed class FakeHost : IRainbowModHost
    {
        public string DataFolderPath = Path.Combine(Path.GetTempPath(), "rainbow-mods-tests-" + Guid.NewGuid().ToString("N"));
        public readonly RainbowModSettings CurrentSettings = new RainbowModSettings();
        public readonly List<LoadedMod> Mods = new List<LoadedMod>();
        public readonly List<(string Title, string Text)> Notices = new List<(string, string)>();
        public readonly List<(RainbowAskRequest Request, Action<RainbowAskAnswer> Answer)> Asks = new List<(RainbowAskRequest, Action<RainbowAskAnswer>)>();
        public readonly ConcurrentQueue<string> Lines = new ConcurrentQueue<string>();

        public static readonly Assembly ModA = typeof(FakeHost).Assembly;
        public static readonly Assembly ModB = typeof(FakeModB.ModB).Assembly;

        public FakeHost()
        {
            Mods.Add(new LoadedMod { Id = "test.moda", Name = "Mod A", Version = "1.4.0", Assemblies = { ModA }, HarmonyIds = { "test.moda.harmony" }, LogSource = "Mod A" });
            Mods.Add(new LoadedMod { Id = "test.modb", Name = "Mod B", Version = "2.0.1", Assemblies = { ModB }, LogSource = "Mod B" });
            Mods.Add(new LoadedMod { Id = "someone.else", Name = "Not Rainbow", Version = "0.9" });
        }

        public string StackKey => "test";
        public string HostGame => "fake-game";
        public string HostGameVersion => "1.0.3";
        public string Loader => "fakeloader";
        public string LoaderVersion => "5.4.23";
        public string DataFolder => DataFolderPath;
        public bool IsDevelopment { get; set; }
        public IReadOnlyList<LoadedMod> LoadedMods() => Mods.ToList();
        public LoadedMod ModFor(object mod)
        {
            if (mod is string id) return Mods.FirstOrDefault(m => m.Id == id);
            var assembly = mod as Assembly ?? mod.GetType().Assembly;
            return Mods.FirstOrDefault(m => m.Assemblies.Contains(assembly));
        }
        public RainbowModSettings Settings => CurrentSettings;
        public void ShowNotice(string title, string text) { lock (Notices) Notices.Add((title, text)); }
        public void AskToSend(RainbowAskRequest request, Action<RainbowAskAnswer> answer) { lock (Asks) Asks.Add((request, answer)); }
        public void Log(RainbowLogLevel level, string text) => Lines.Enqueue(level + " " + text);
    }

    internal static class Wait
    {
        public static bool Until(Func<bool> condition, int timeoutMs = 5000)
        {
            var deadline = DateTime.UtcNow.AddMilliseconds(timeoutMs);
            while (DateTime.UtcNow < deadline)
            {
                RainbowModCore.DrainForTests();
                if (condition()) return true;
                Thread.Sleep(20);
            }
            RainbowModCore.DrainForTests();
            return condition();
        }
    }
}
