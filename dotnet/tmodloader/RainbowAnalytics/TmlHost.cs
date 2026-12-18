using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Reflection;
using RainbowAnalytics.Mods;
using Terraria;
using Terraria.ModLoader;

namespace RainbowAnalytics
{
    /// <summary>What the shared mod core needs to know about tModLoader and Terraria.</summary>
    internal sealed class TmlHost : IRainbowModHost
    {
        private readonly Mod _self;

        public TmlHost(Mod self, RainbowModSettings settings)
        {
            _self = self;
            Settings = settings;
        }

        public string StackKey => "tmodloader";
        public string HostGame => "terraria";
        public string HostGameVersion => (Main.versionNumber ?? "").TrimStart('v');
        public string Loader => "tmodloader";
        public string LoaderVersion => BuildInfo.tMLVersion?.ToString() ?? "";
        public RainbowModSettings Settings { get; }

        /// <summary>Inside tModLoader's save folder (Documents/My Games/Terraria/tModLoader), shared by every character and world.</summary>
        public string DataFolder => Path.Combine(Main.SavePath, "RainbowAnalytics");

        /// <summary>
        /// The author's own machine: a debugger attached, RAINBOW_ENVIRONMENT=development, or an enabled
        /// mod that also has a folder in ModSources (built locally with Develop Mods).
        /// </summary>
        public bool IsDevelopment =>
            Debugger.IsAttached
            || string.Equals(Environment.GetEnvironmentVariable("RAINBOW_ENVIRONMENT"), "development", StringComparison.OrdinalIgnoreCase)
            || HasLocalSource(ModLoader.Mods.Select(m => m.Name), Path.Combine(Program.SavePathShared ?? "", "ModSources"));

        internal static bool HasLocalSource(IEnumerable<string> modNames, string modSources)
        {
            try
            {
                return !string.IsNullOrEmpty(modSources)
                    && Directory.Exists(modSources)
                    && modNames.Any(name => name != "ModLoader" && File.Exists(Path.Combine(modSources, name, "build.txt")));
            }
            catch (Exception)
            {
                return false;
            }
        }

        public IReadOnlyList<LoadedMod> LoadedMods() => ModLoader.Mods.Select(ToLoadedMod).ToList();

        /// <summary>Your Mod (this), its assembly (Code), or its internal name ("CalamityMod").</summary>
        public LoadedMod ModFor(object mod)
        {
            switch (mod)
            {
                case Mod m:
                    return ToLoadedMod(m);
                case string name:
                    return ModLoader.TryGetMod(name, out Mod byName) ? ToLoadedMod(byName) : null;
                case Assembly assembly:
                    Mod owner = ModLoader.Mods.FirstOrDefault(m => m.Code == assembly);
                    return owner == null ? null : ToLoadedMod(owner);
                default:
                    return null;
            }
        }

        private static LoadedMod ToLoadedMod(Mod mod)
        {
            var loaded = new LoadedMod
            {
                Id = mod.Name,
                Name = mod.DisplayName,
                Version = mod.Version?.ToString(),
                // Each mod's Logger is a log4net logger named after the mod (see LogWatcher).
                LogSource = mod.Name,
            };
            if (mod.Code != null)
                loaded.Assemblies.Add(mod.Code);
            loaded.HarmonyIds.Add(mod.Name);
            return loaded;
        }

        public void ShowNotice(string title, string text)
        {
            _self.Logger.Info($"{title}: {text}");
            RainbowSystem.WhenInWorld(() => RainbowSystem.Chat($"[c/FF6EC7:{title}]: {text}"));
        }

        public void AskToSend(RainbowAskRequest request, Action<RainbowAskAnswer> answer)
        {
            if (Main.dedServ)
            {
                // A dedicated server has nobody to ask: in ask mode it sends nothing.
                answer(RainbowAskAnswer.No);
                return;
            }
            RainbowSystem.Ask(ModNames(request), answer);
        }

        public void Log(RainbowLogLevel level, string text)
        {
            // Never Error: Rainbow's own problems must not look like a mod's crash.
            if (level >= RainbowLogLevel.Warning)
                _self.Logger.Warn(text);
            else if (level == RainbowLogLevel.Info)
                _self.Logger.Info(text);
            else
                _self.Logger.Debug(text);
        }

        /// <summary>"More Kegs" or "More Kegs, Better Beds": the mods this report would go to.</summary>
        internal static string ModNames(RainbowAskRequest request) =>
            request?.ModNames != null && request.ModNames.Count > 0 ? string.Join(", ", request.ModNames) : "A mod";
    }
}
