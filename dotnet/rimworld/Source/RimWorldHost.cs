using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Reflection;
using RainbowAnalytics.Mods;
using RimWorld;
using Verse;

namespace RainbowAnalytics.RimWorld
{
    /// <summary>What the shared mod core needs to know about RimWorld and its mod list.</summary>
    internal sealed class RimWorldHost : IRainbowModHost
    {
        private List<LoadedMod> _mods;

        public RimWorldHost(RainbowModSettings settings) => Settings = settings;

        public string StackKey => "rimworld";
        public string HostGame => "rimworld";
        public string HostGameVersion => VersionControl.CurrentVersionString;
        // RimWorld loads mods itself; Harmony is a mod and shows up in the mod list with its version.
        public string Loader => "rimworld";
        public string LoaderVersion => VersionControl.CurrentVersionString;
        public RainbowModSettings Settings { get; }

        /// <summary>Next to RimWorld's own Config and Saves folders (…/Ludeon Studios/RimWorld by Ludeon Studios).</summary>
        public string DataFolder => Path.Combine(GenFilePaths.SaveDataFolderPath, "RainbowAnalytics");

        /// <summary>
        /// The author's own machine: a debugger attached, RAINBOW_ENVIRONMENT=development, or an active
        /// mod in the game's local Mods folder (not the Workshop) with a .csproj in it, which is how
        /// RimWorld mods are developed. Dev mode alone doesn't count: players turn it on to debug.
        /// </summary>
        public bool IsDevelopment =>
            Debugger.IsAttached
            || string.Equals(Environment.GetEnvironmentVariable("RAINBOW_ENVIRONMENT"), "development", StringComparison.OrdinalIgnoreCase)
            || LoadedModManager.RunningModsListForReading.Any(m => IsLocalSource(m.RootDir, GenFilePaths.ModsFolderPath));

        internal static bool IsLocalSource(string modRoot, string localModsFolder)
        {
            try
            {
                if (string.IsNullOrEmpty(modRoot) || string.IsNullOrEmpty(localModsFolder))
                    return false;
                string root = Path.GetFullPath(modRoot).TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
                string mods = Path.GetFullPath(localModsFolder).TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
                if (!root.StartsWith(mods + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase))
                    return false;
                return Directory.GetFiles(root, "*.csproj", SearchOption.AllDirectories).Length > 0;
            }
            catch (Exception)
            {
                return false;
            }
        }

        public IReadOnlyList<LoadedMod> LoadedMods()
        {
            var mods = new List<LoadedMod>();
            foreach (ModContentPack pack in LoadedModManager.RunningModsListForReading)
                mods.Add(ToLoadedMod(pack));
            _mods = mods;
            return mods;
        }

        /// <summary>Your Mod (this), its ModContentPack (Content), its assembly, or its packageId.</summary>
        public LoadedMod ModFor(object mod)
        {
            var mods = _mods ?? (List<LoadedMod>)LoadedMods();
            string id = mod switch
            {
                Mod m => m.Content?.PackageIdPlayerFacing,
                ModContentPack pack => pack.PackageIdPlayerFacing,
                string s => s,
                _ => null,
            };
            if (id != null)
                return mods.FirstOrDefault(m => string.Equals(m.Id, id, StringComparison.OrdinalIgnoreCase));
            if (mod is Assembly assembly)
                return mods.FirstOrDefault(m => m.Assemblies.Contains(assembly));
            return null;
        }

        private static LoadedMod ToLoadedMod(ModContentPack pack)
        {
            var mod = new LoadedMod
            {
                Id = pack.PackageIdPlayerFacing,
                Name = pack.Name,
                Version = ModVersion(pack),
                // Errors with no mod code in their stack (a failed XML patch) are matched to a mod by
                // the file path or "[Mod Name]" prefix in the text; see ModMentionedIn.
                LogSource = pack.PackageIdPlayerFacing,
            };
            // Most mods name their Harmony instance after their packageId; the core also matches a
            // patch by the assembly it lives in, so other ids are still attributed.
            mod.HarmonyIds.Add(pack.PackageIdPlayerFacing);
            foreach (Assembly assembly in pack.assemblies?.loadedAssemblies ?? new List<Assembly>())
                mod.Assemblies.Add(assembly);
            return mod;
        }

        private static List<(string root, string prefix, string id)> _mentions;

        /// <summary>
        /// The packageId of the active mod an error's text points at, or null. RimWorld names the mod
        /// in errors that have none of its code in the stack: a failed patch operation starts with
        /// "[Mod Name]" and gives "file: …/Patches/x.xml" inside the mod's folder.
        /// </summary>
        internal static string ModMentionedIn(string text)
        {
            if (string.IsNullOrEmpty(text))
                return null;
            var mentions = _mentions ??= LoadedModManager.RunningModsListForReading
                .Where(m => !m.IsOfficialMod)
                .Select(m => (Normalize(m.RootDir), "[" + m.Name + "]", m.PackageIdPlayerFacing))
                .ToList();
            return ModMentionedIn(text, mentions);
        }

        internal static string ModMentionedIn(string text, IEnumerable<(string root, string prefix, string id)> mods)
        {
            string normalized = Normalize(text);
            foreach (var (root, prefix, id) in mods)
            {
                if (text.StartsWith(prefix, StringComparison.Ordinal))
                    return id;
                if (!string.IsNullOrEmpty(root) && normalized.IndexOf(root + "/", StringComparison.OrdinalIgnoreCase) >= 0)
                    return id;
            }
            return null;
        }

        private static string Normalize(string path) => (path ?? "").Replace('\\', '/').TrimEnd('/');

        /// <summary>About.xml's modVersion; Ludeon's own content (Core, DLCs) carries the game version.</summary>
        private static string ModVersion(ModContentPack pack)
        {
            string version = pack.ModMetaData?.ModVersion;
            if (!string.IsNullOrEmpty(version))
                return version;
            return pack.IsOfficialMod ? VersionControl.CurrentVersionString : "";
        }

        public void ShowNotice(string title, string text) =>
            MainThread.WhenIdle(() => Find.WindowStack.Add(new Dialog_MessageBox(text, title: title)));

        public void AskToSend(RainbowAskRequest request, Action<RainbowAskAnswer> answer) =>
            MainThread.WhenIdle(() =>
            {
                var dialog = new Dialog_MessageBox(
                    "RainbowAnalytics_AskText".Translate(ModNames(request)),
                    "RainbowAnalytics_AskYes".Translate(), () => answer(RainbowAskAnswer.Yes),
                    "RainbowAnalytics_AskNo".Translate(), () => answer(RainbowAskAnswer.No),
                    "RainbowAnalytics_AskTitle".Translate());
                dialog.buttonCText = "RainbowAnalytics_AskAlways".Translate();
                dialog.buttonCAction = () => answer(RainbowAskAnswer.Always);
                Find.WindowStack.Add(dialog);
            });

        public void Log(RainbowLogLevel level, string text)
        {
            // Never Log.Error: Rainbow's own problems must not look like a mod's red error.
            if (level >= RainbowLogLevel.Warning)
                Verse.Log.Warning("[Rainbow Analytics] " + text);
            else if (level == RainbowLogLevel.Info || Prefs.DevMode)
                Verse.Log.Message("[Rainbow Analytics] " + text);
        }

        /// <summary>"More Kegs" or "More Kegs, Better Beds": the mods this report would go to.</summary>
        internal static string ModNames(RainbowAskRequest request) =>
            request?.ModNames != null && request.ModNames.Count > 0 ? string.Join(", ", request.ModNames) : "A mod";
    }
}
