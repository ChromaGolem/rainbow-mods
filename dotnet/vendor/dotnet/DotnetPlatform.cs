using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
#if !RAINBOW_NO_HTTPCLIENT
using System.Net.Http;
using System.Net.Http.Headers;
#endif
using System.Reflection;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;
using RainbowAnalyticsSDK.Core;

namespace RainbowAnalyticsSDK.Internal
{
    // The .NET side of the client core's interfaces: HttpClient, a small JSON file instead of
    // PlayerPrefs, and device details from the runtime and the OS.

    /// <summary>Work that must run on the game thread, handed back from HTTP callbacks. Drained by RainbowAnalytics.Update.</summary>
    internal sealed class GameThreadQueue
    {
        private readonly ConcurrentQueue<Action> _work = new ConcurrentQueue<Action>();

        public void Post(Action work) => _work.Enqueue(work);

        public void Drain()
        {
            // Only what was queued before this call: a callback that queues more waits a frame
            int count = _work.Count;
            for (int i = 0; i < count && _work.TryDequeue(out var work); i++)
            {
                try { work(); }
                catch (Exception e) { Debug.WriteLine("[RainbowAnalytics] A callback failed: " + e); }
            }
        }
    }

#if !RAINBOW_NO_HTTPCLIENT
    // The mod libraries (ChromaGolem/rainbow-mods, a copy in dotnet/vendor) compile this file without HttpClient: many Unity games strip
    // System.Net.Http.dll, so they send with HttpWebRequest instead.
    internal sealed class HttpTransport : ITransport, IUploader
    {
        private const int TimeoutSeconds = 15;
        private static readonly HttpClient Http = new HttpClient { Timeout = TimeSpan.FromSeconds(TimeoutSeconds) };
        private readonly GameThreadQueue _gameThread;

        static HttpTransport()
        {
            Http.DefaultRequestHeaders.UserAgent.Add(new ProductInfoHeaderValue("RainbowAnalytics-dotnet", RainbowAnalyticsInfo.Version));
        }

        public HttpTransport(GameThreadQueue gameThread) { _gameThread = gameThread; }

        public void Post(string url, byte[] body, string authorization, Action<long, string> done) =>
            Send(() => Request(HttpMethod.Post, url, body, "application/json", authorization, null), done);

        public void Put(string url, byte[] body, IDictionary<string, string> headers, Action<long, string> done) =>
            Send(() => Request(HttpMethod.Put, url, body, null, null, headers), done);

        public bool TrySendBlocking(string url, byte[] body, string authorization, int timeoutMs, out long code)
        {
            code = 0;
            if (timeoutMs <= 0) return false;
            try
            {
                using (var cancel = new CancellationTokenSource(timeoutMs))
                {
                    // On a pool thread, so a game's SynchronizationContext can't deadlock the wait
                    var task = Task.Run(async () =>
                    {
                        using (var request = Request(HttpMethod.Post, url, body, "application/json", authorization, null))
                        using (var response = await Http.SendAsync(request, cancel.Token).ConfigureAwait(false))
                            return (long)response.StatusCode;
                    });
                    if (!task.Wait(timeoutMs)) return false;
                    code = task.Result;
                    return true;
                }
            }
            catch (Exception)
            {
                return false;
            }
        }

        private void Send(Func<HttpRequestMessage> build, Action<long, string> done)
        {
            Task.Run(async () =>
            {
                long code = 0;
                string text = null;
                try
                {
                    using (var request = build())
                    using (var response = await Http.SendAsync(request).ConfigureAwait(false))
                    {
                        code = (long)response.StatusCode;
                        text = await response.Content.ReadAsStringAsync().ConfigureAwait(false);
                    }
                }
                catch (Exception)
                {
                    code = 0;   // no connection, DNS, timeout: the client keeps the batch and retries
                }
                _gameThread.Post(() => done(code, text));
            });
        }

        private static HttpRequestMessage Request(HttpMethod method, string url, byte[] body, string contentType,
                                                  string authorization, IDictionary<string, string> headers)
        {
            var request = new HttpRequestMessage(method, url) { Content = new ByteArrayContent(body ?? new byte[0]) };
            if (contentType != null) request.Content.Headers.ContentType = new MediaTypeHeaderValue(contentType);
            if (authorization != null) request.Headers.TryAddWithoutValidation("Authorization", authorization);
            if (headers != null)
            {
                foreach (var header in headers)
                {
                    // Signed storage links name content headers (Content-Type, Content-MD5) that belong on the body
                    if (!request.Headers.TryAddWithoutValidation(header.Key, header.Value))
                        request.Content.Headers.TryAddWithoutValidation(header.Key, header.Value);
                }
            }
            return request;
        }
    }
#endif

    /// <summary>The player id, session count, consent and unsent-event backup, as one small JSON file.</summary>
    internal sealed class FileStore : IStore
    {
        public const string FileName = "rainbow-analytics.json";
        private readonly string _path;
        private readonly object _lock = new object();
        private Dictionary<string, string> _values;
        private bool _dirty;

        public FileStore(string folder)
        {
            _path = Path.Combine(folder, FileName);
        }

        public string GetString(string key)
        {
            lock (_lock)
            {
                Load();
                return _values.TryGetValue(key, out var value) ? value : null;
            }
        }

        public void SetString(string key, string value)
        {
            lock (_lock)
            {
                Load();
                if (value == null) _dirty |= _values.Remove(key);
                else if (!_values.TryGetValue(key, out var old) || old != value) { _values[key] = value; _dirty = true; }
            }
        }

        public void Save()
        {
            lock (_lock)
            {
                if (!_dirty || _values == null) return;
                try
                {
                    Directory.CreateDirectory(Path.GetDirectoryName(_path));
                    var copy = new Dictionary<string, object>();
                    foreach (var pair in _values) copy[pair.Key] = pair.Value;
                    // Written beside the file, then swapped in, so a crash mid-write can't lose the player id
                    string temp = _path + ".tmp";
                    File.WriteAllText(temp, Json.Write(copy), new UTF8Encoding(false));
                    if (File.Exists(_path)) File.Replace(temp, _path, null);
                    else File.Move(temp, _path);
                    _dirty = false;
                }
                catch (Exception e)
                {
                    Debug.WriteLine("[RainbowAnalytics] Couldn't save " + _path + ": " + e.Message);
                }
            }
        }

        private void Load()
        {
            if (_values != null) return;
            _values = new Dictionary<string, string>();
            try
            {
                if (!File.Exists(_path)) return;
                if (Json.Read(File.ReadAllText(_path)) is Dictionary<string, object> data)
                    foreach (var pair in data)
                        if (pair.Value != null) _values[pair.Key] = Convert.ToString(pair.Value, System.Globalization.CultureInfo.InvariantCulture);
            }
            catch (Exception e)
            {
                Debug.WriteLine("[RainbowAnalytics] Couldn't read " + _path + ", starting fresh: " + e.Message);
            }
        }
    }

    internal sealed class DotnetLog : ILog
    {
        public volatile bool InfoEnabled = true;
        public volatile bool VerboseEnabled;
        public Action<RALogLevel, string> Sink;

        public void Info(string message) { if (InfoEnabled) Write(RALogLevel.Info, message); }
        public void Verbose(string message) { if (VerboseEnabled) Write(RALogLevel.Verbose, message); }
        public void Warning(string message) => Write(RALogLevel.Warning, message);

        private void Write(RALogLevel level, string message)
        {
            var sink = Sink;
            if (sink != null)
            {
                try { sink(level, message); } catch (Exception) { }
                return;
            }
            // The console for players' log files and terminals, the debugger's Output window for development
            try
            {
                if (level == RALogLevel.Warning) Console.Error.WriteLine(message);
                else Console.WriteLine(message);
            }
            catch (Exception) { }
            if (Debugger.IsAttached) Debugger.Log(0, "RainbowAnalytics", message + "\n");
        }
    }

    internal static class DotnetPlatform
    {
        /// <summary>The game's own assembly: the entry assembly, unless a host (a test runner) has none.</summary>
        public static Assembly GameAssembly(Assembly fallback = null) => Assembly.GetEntryAssembly() ?? fallback ?? typeof(DotnetPlatform).Assembly;

        /// <summary>The &lt;Version&gt; of the game's .csproj (its informational version, without a +commit suffix).</summary>
        public static string GameVersion(Assembly game)
        {
            try
            {
                string version = game.GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion;
                if (string.IsNullOrEmpty(version)) version = game.GetName().Version?.ToString(3);
                if (string.IsNullOrEmpty(version)) return "0.0.0";
                int plus = version.IndexOf('+');
                return plus > 0 ? version.Substring(0, plus) : version;
            }
            catch (Exception) { return "0.0.0"; }
        }

        /// <summary>True for a Debug build of the game (the JIT optimizer is off) or when a debugger is attached.</summary>
        public static bool IsDevelopmentRun(Assembly game)
        {
            if (Debugger.IsAttached) return true;
            try
            {
                var debuggable = game.GetCustomAttribute<DebuggableAttribute>();
                return debuggable != null && debuggable.IsJITOptimizerDisabled;
            }
            catch (Exception) { return false; }
        }

        public static string DefaultDataFolder(Assembly game)
        {
            string name = "Game";
            try { name = game.GetName().Name ?? name; } catch (Exception) { }
            string root = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
            if (string.IsNullOrEmpty(root)) root = Path.GetTempPath();
            return Path.Combine(root, name, "RainbowAnalytics");
        }

        public static string PlatformName()
        {
            if (RuntimeInformation.IsOSPlatform(OSPlatform.Create("ANDROID"))) return "android";
            if (RuntimeInformation.IsOSPlatform(OSPlatform.Create("IOS"))) return "ios";
            if (RuntimeInformation.IsOSPlatform(OSPlatform.Create("TVOS"))) return "tvos";
            if (RuntimeInformation.IsOSPlatform(OSPlatform.Create("BROWSER"))) return "webgl";
            if (RuntimeInformation.IsOSPlatform(OSPlatform.Windows)) return "windows";
            if (RuntimeInformation.IsOSPlatform(OSPlatform.OSX)) return "mac_osx";
            if (RuntimeInformation.IsOSPlatform(OSPlatform.Linux)) return "linux";
            return "unknown";
        }

        public static bool IsDesktop(string platform) => platform == "windows" || platform == "mac_osx" || platform == "linux";

        public static DeviceInfo ReadDevice(RainbowOptions options, string build)
        {
            string platform = PlatformName();
            var device = new DeviceInfo
            {
                Platform = platform,
                OsVersion = platform + " " + OsVersionNumber(),
                Build = build,
                EngineVersion = string.IsNullOrEmpty(options.EngineVersion) ? "dotnet " + RuntimeVersion() : options.EngineVersion,
                CpuCores = Environment.ProcessorCount,
                CpuModel = CpuModel(platform),
                GpuModel = options.GpuModel ?? "",
                GpuMemoryMb = Math.Max(0, options.GpuMemoryMb),
                SystemMemoryMb = SystemMemoryMb(platform),
            };
            if (platform == "linux")
            {
                // The PC's maker and model, as Unity reports it; nothing that identifies the person
                string vendor = ReadLine("/sys/class/dmi/id/sys_vendor"), product = ReadLine("/sys/class/dmi/id/product_name");
                if (!string.IsNullOrEmpty(product)) device.Device = product;
                if (!string.IsNullOrEmpty(vendor)) device.Manufacturer = vendor.Split(' ')[0].ToLowerInvariant();
            }
            return device;
        }

        public static string RuntimeVersion()
        {
            string description = RuntimeInformation.FrameworkDescription ?? "";
            var match = Regex.Match(description, @"\d+\.\d+(\.\d+)?");
            return match.Success ? match.Value : Environment.Version.ToString(3);
        }

        private static string OsVersionNumber()
        {
            try
            {
                var version = Environment.OSVersion.Version;
                if (version.Major > 0) return version.Major + "." + version.Minor + "." + Math.Max(0, version.Build);
                var match = Regex.Match(RuntimeInformation.OSDescription ?? "", @"\d+\.\d+(\.\d+)?");
                return match.Success ? match.Value : "0.0.0";
            }
            catch (Exception) { return "0.0.0"; }
        }

        private static string CpuModel(string platform)
        {
            try
            {
                if (platform == "linux" || platform == "android")
                {
                    foreach (string line in File.ReadLines("/proc/cpuinfo"))
                        if (line.StartsWith("model name", StringComparison.Ordinal) || line.StartsWith("Hardware", StringComparison.Ordinal))
                            return line.Substring(line.IndexOf(':') + 1).Trim();
                }
                if (platform == "windows") return (Environment.GetEnvironmentVariable("PROCESSOR_IDENTIFIER") ?? "").Trim();
            }
            catch (Exception) { }
            return RuntimeInformation.ProcessArchitecture.ToString().ToLowerInvariant();
        }

        private static int SystemMemoryMb(string platform)
        {
            try
            {
#if NET
                long total = GC.GetGCMemoryInfo().TotalAvailableMemoryBytes;
                if (total > 0 && total < long.MaxValue / 2) return (int)(total / (1024 * 1024));
#endif
                if (platform == "linux" || platform == "android")
                {
                    string line = File.ReadLines("/proc/meminfo").FirstOrDefault(l => l.StartsWith("MemTotal:", StringComparison.Ordinal));
                    var match = line == null ? null : Regex.Match(line, @"\d+");
                    if (match != null && match.Success) return (int)(long.Parse(match.Value) / 1024);
                }
            }
            catch (Exception) { }
            return 0;
        }

        private static string ReadLine(string path)
        {
            try { return File.Exists(path) ? File.ReadAllText(path).Trim() : null; }
            catch (Exception) { return null; }
        }

        /// <summary>The process's resident memory, read fresh (Environment.WorkingSet doesn't cache).</summary>
        public static long AppMemoryBytes() => Environment.WorkingSet;

        public static long ManagedMemoryBytes() => GC.GetTotalMemory(false);

        public static string ConnectionType()
        {
            try { return System.Net.NetworkInformation.NetworkInterface.GetIsNetworkAvailable() ? "lan" : "offline"; }
            catch (Exception) { return "lan"; }   // some platforms refuse to say: assume a connection and let sends find out
        }

        /// <summary>The system's own crash reports for this game (macOS keeps them; elsewhere there's nothing standard).</summary>
        public static IPlatformCrashes CrashSources(string platform, Assembly game)
        {
            if (platform != "mac_osx") return null;
            string process = null;
            try { process = Process.GetCurrentProcess().ProcessName; } catch (Exception) { }
            string home = Environment.GetFolderPath(Environment.SpecialFolder.Personal);
            return new DesktopCrashFiles(null, Path.Combine(home, "Library", "Logs", "DiagnosticReports"), game.GetName().Name, process);
        }
    }
}
