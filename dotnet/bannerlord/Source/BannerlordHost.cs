using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using RainbowAnalytics.Mods;
using TaleWorlds.Library;
using TaleWorlds.ModuleManager;

namespace RainbowAnalytics.Bannerlord
{
    /// <summary>What the shared mod core needs to know about Bannerlord and its module list.</summary>
    internal sealed class BannerlordHost : IRainbowModHost
    {
        internal const string ModuleId = "RainbowAnalytics";

        private readonly BannerlordSettings _settings;
        private readonly Action<Action> _onMainThread;
        private List<LoadedMod> _mods;

        public BannerlordHost(string dataFolder, BannerlordSettings settings, Action<Action> onMainThread)
        {
            DataFolder = dataFolder;
            _settings = settings;
            _onMainThread = onMainThread;
        }

        /// <summary>Documents\Mount and Blade II Bannerlord\Configs, where the game keeps engine_config.txt and BannerlordConfig.txt.</summary>
        internal static string ConfigsFolder =>
            Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments), "Mount and Blade II Bannerlord", "Configs");

        public string StackKey => "bannerlord";
        public string HostGame => "bannerlord";
        public string DataFolder { get; }
        public RainbowModSettings Settings => _settings.Core;

        public string HostGameVersion
        {
            get
            {
                try { return ModuleIndex.CleanVersion(TaleWorlds.Engine.Utilities.GetApplicationVersionWithBuildNumber().ToString()); }
                catch (Exception) { return ""; }
            }
        }

        /// <summary>"blse" when the game was started through the Bannerlord Software Extender, else the game's own launcher.</summary>
        public string Loader => Blse != null ? "blse" : "bannerlord";

        public string LoaderVersion
        {
            get
            {
                var blse = Blse;
                if (blse == null) return HostGameVersion;
                try { return blse.GetName().Version?.ToString() ?? ""; }
                catch (Exception) { return ""; }
            }
        }

        private static System.Reflection.Assembly Blse =>
            AppDomain.CurrentDomain.GetAssemblies().FirstOrDefault(a => a.GetName().Name.StartsWith("Bannerlord.BLSE", StringComparison.Ordinal));

        /// <summary>
        /// The author's own PC: a debugger attached (how most Bannerlord mods are debugged), DevelopmentData=true
        /// in the ini (or rainbow.development on), or RAINBOW_ENVIRONMENT=development.
        /// </summary>
        public bool IsDevelopment =>
            Debugger.IsAttached || _settings.Development ||
            string.Equals(Environment.GetEnvironmentVariable("RAINBOW_ENVIRONMENT"), "development", StringComparison.OrdinalIgnoreCase);

        public IReadOnlyList<LoadedMod> LoadedMods()
        {
            var entries = new List<ModuleEntry>();
            // The modules this run loaded, in load order (the launcher's ticked list)
            string[] active = TaleWorlds.Engine.Utilities.GetModulesNames() ?? new string[0];
            foreach (ModuleInfo info in ModuleHelper.GetModuleInfos(active))
            {
                if (info == null) continue;
                var entry = new ModuleEntry
                {
                    Id = info.Id,
                    Name = info.Name,
                    Version = info.Version.ToString(),
                    FolderPath = info.FolderPath,
                    IsOfficial = info.IsOfficial,
                };
                foreach (SubModuleInfo sub in info.SubModules ?? new List<SubModuleInfo>())
                {
                    if (!string.IsNullOrEmpty(sub.DLLName)) entry.DllNames.Add(sub.DLLName);
                    if (sub.Assemblies != null) entry.DllNames.AddRange(sub.Assemblies);
                }
                entries.Add(entry);
            }
            _mods = ModuleIndex.Build(entries, AppDomain.CurrentDomain.GetAssemblies());
            return _mods;
        }

        public LoadedMod ModFor(object mod)
        {
            // Read the list again when an object isn't found: a module's dll may have loaded since
            var found = ModuleIndex.Find(_mods ?? (List<LoadedMod>)LoadedMods(), mod);
            return found ?? ModuleIndex.Find((List<LoadedMod>)LoadedMods(), mod);
        }

        public void ShowNotice(string title, string text) => _onMainThread(() =>
            InformationManager.ShowInquiry(new InquiryData(
                title, text + "\n\nYou can turn it off later in " + ShortSettingsPath + " or with the console command rainbow.off.",
                true, true, "OK", "Turn off",
                () => { }, () => _settings.Set("SendCrashReports", false),
                "", 0f, null, null, null), true, false));

        public void AskToSend(RainbowAskRequest request, Action<RainbowAskAnswer> answer) => _onMainThread(() =>
            InformationManager.ShowInquiry(new InquiryData(
                "Rainbow Analytics",
                request.Question + "\n\n" + request.Summary + "\n\n" + request.Details +
                "\n\nTo send without asking, set AskBeforeSending=false in " + ShortSettingsPath + ".",
                true, true, "Send", "Don't send",
                () => answer(RainbowAskAnswer.Yes), () => answer(RainbowAskAnswer.No),
                "", 0f, null, null, null),
                true, false));

        private static string ShortSettingsPath => @"Documents\Mount and Blade II Bannerlord\Configs\RainbowAnalytics\" + BannerlordSettings.FileName;

        public void Log(RainbowLogLevel level, string text)
        {
            // rgl_log is where Bannerlord players and BUTR's tools look; never an error dialog
            try { TaleWorlds.Library.Debug.Print("[Rainbow Analytics] " + text); }
            catch (Exception) { }
        }
    }
}
