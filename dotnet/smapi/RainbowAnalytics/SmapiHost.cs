using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Reflection;
using RainbowAnalytics.Mods;
using StardewModdingAPI;

namespace RainbowAnalytics.Smapi
{
    /// <summary>What the shared mod core needs to know about SMAPI and Stardew Valley.</summary>
    internal sealed class SmapiHost : IRainbowModHost
    {
        private readonly IModHelper _helper;
        private readonly IMonitor _monitor;
        private readonly StardewUi _ui;
        private List<LoadedMod> _mods;

        public SmapiHost(IModHelper helper, IMonitor monitor, StardewUi ui, RainbowModSettings settings)
        {
            _helper = helper;
            _monitor = monitor;
            _ui = ui;
            Settings = settings;
        }

        public string StackKey => "smapi";
        public string HostGame => "stardew-valley";
        public string HostGameVersion => StardewUi.GameVersion() ?? "unknown";
        public string Loader => "smapi";
        public string LoaderVersion => Constants.ApiVersion.ToString();
        public RainbowModSettings Settings { get; }

        /// <summary>
        /// Next to SMAPI's own per-mod global data (%AppData%/StardewValley/.smapi/mod-data), so the
        /// install id and queue are shared by every save and survive reinstalling the mod.
        /// </summary>
        public string DataFolder => Path.Combine(Constants.DataPath, ".smapi", "mod-data", "chromagolem.rainbowanalytics");

        /// <summary>
        /// The author's own machine: a debugger attached (launching from Visual Studio or Rider, which
        /// ModBuildConfig sets up), SMAPI's DeveloperMode turned on, or RAINBOW_ENVIRONMENT=development.
        /// Those runs go to the mod's Development data, out of its real reports.
        /// </summary>
        public bool IsDevelopment =>
            Debugger.IsAttached
            || string.Equals(Environment.GetEnvironmentVariable("RAINBOW_ENVIRONMENT"), "development", StringComparison.OrdinalIgnoreCase)
            || SmapiDeveloperMode(Path.Combine(Constants.GamePath, "smapi-internal"));

        public IReadOnlyList<LoadedMod> LoadedMods()
        {
            var mods = new List<LoadedMod>();
            foreach (IModInfo info in _helper.ModRegistry.GetAll())
                mods.Add(ToLoadedMod(info));
            _mods = mods;
            return mods;
        }

        /// <summary>
        /// Accepts what a Stardew mod has to hand: its Mod (this), its IManifest or IModInfo, its
        /// assembly, or its unique id.
        /// </summary>
        public LoadedMod ModFor(object mod)
        {
            var mods = _mods ?? (List<LoadedMod>)LoadedMods();
            string id = mod switch
            {
                IMod m => m.ModManifest?.UniqueID,
                IModInfo info => info.Manifest?.UniqueID,
                IManifest manifest => manifest.UniqueID,
                string s => s,
                _ => null,
            };
            if (id != null)
                return Find(mods, id) ?? (_helper.ModRegistry.Get(id) is IModInfo found ? Remember(ToLoadedMod(found)) : null);
            if (mod is Assembly assembly)
                return mods.FirstOrDefault(m => m.Assemblies.Contains(assembly));
            return null;
        }

        private static LoadedMod Find(List<LoadedMod> mods, string id) =>
            mods.FirstOrDefault(m => string.Equals(m.Id, id, StringComparison.OrdinalIgnoreCase));

        private LoadedMod Remember(LoadedMod mod)
        {
            _mods?.Add(mod);
            return mod;
        }

        private static LoadedMod ToLoadedMod(IModInfo info)
        {
            var mod = new LoadedMod
            {
                Id = info.Manifest.UniqueID,
                Name = info.Manifest.Name,
                Version = info.Manifest.Version?.ToString(),
                // Monitor source we pass to the core is the mod's unique id (see MonitorPatch)
                LogSource = info.Manifest.UniqueID,
            };
            // SMAPI convention: new Harmony(ModManifest.UniqueID)
            mod.HarmonyIds.Add(info.Manifest.UniqueID);
            Assembly assembly = ModAssembly(info);
            if (assembly != null)
                mod.Assemblies.Add(assembly);
            return mod;
        }

        /// <summary>
        /// The mod's code. SMAPI rewrites and loads mod DLLs from memory, so Assembly.Location is empty;
        /// the IModInfo SMAPI hands out is its internal ModMetadata, whose Mod property is the instance.
        /// </summary>
        internal static Assembly ModAssembly(object modInfo) => ModInstance(modInfo)?.GetType().Assembly;

        /// <summary>The mod's Mod instance behind an IModInfo, or null (content packs have none).</summary>
        internal static IMod ModInstance(object modInfo)
        {
            try
            {
                var property = modInfo?.GetType().GetProperty("Mod", BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance);
                return property?.GetValue(modInfo) as IMod;
            }
            catch (Exception)
            {
                return null;
            }
        }

        /// <summary>SMAPI's "DeveloperMode" setting, from smapi-internal/config.user.json or config.json.</summary>
        internal static bool SmapiDeveloperMode(string internalFolder)
        {
            foreach (string name in new[] { "config.user.json", "config.json" })
            {
                try
                {
                    string path = Path.Combine(internalFolder, name);
                    if (!File.Exists(path))
                        continue;
                    bool? value = JsonBool(File.ReadAllText(path), "DeveloperMode");
                    if (value.HasValue)
                        return value.Value;
                }
                catch (Exception)
                {
                    // unreadable config: not development
                }
            }
            return false;
        }

        /// <summary>Reads "key": true|false from SMAPI's commented JSON without a JSON library.</summary>
        internal static bool? JsonBool(string json, string key)
        {
            int at = 0;
            while ((at = json.IndexOf("\"" + key + "\"", at, StringComparison.Ordinal)) >= 0)
            {
                int lineStart = json.LastIndexOf('\n', at) + 1;
                string before = json.Substring(lineStart, at - lineStart);
                at += key.Length + 2;
                if (before.Contains("//"))
                    continue;
                int colon = json.IndexOf(':', at);
                if (colon < 0)
                    return null;
                string rest = json.Substring(colon + 1).TrimStart();
                if (rest.StartsWith("true", StringComparison.Ordinal)) return true;
                if (rest.StartsWith("false", StringComparison.Ordinal)) return false;
                return null;
            }
            return null;
        }

        public void ShowNotice(string title, string text)
        {
            // The SMAPI console is where Stardew players look for what their mods do; show it there
            // now, and in game as a dialogue box the first time the player is free to read it.
            _monitor.Log($"{title}: {text}", LogLevel.Alert);
            _ui.ShowMessageWhenFree($"{title}^^{text}");
        }

        public void AskToSend(RainbowAskRequest request, Action<RainbowAskAnswer> answer) =>
            _ui.AskWhenFree(request, answer);

        public void Log(RainbowLogLevel level, string text) =>
            _monitor.Log(text, level switch
            {
                RainbowLogLevel.Error => LogLevel.Warn, // never Error: our own errors must not look like a mod crash
                RainbowLogLevel.Warning => LogLevel.Warn,
                RainbowLogLevel.Info => LogLevel.Info,
                _ => LogLevel.Trace,
            });
    }
}
