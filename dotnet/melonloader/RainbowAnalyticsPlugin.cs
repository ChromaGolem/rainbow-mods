using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Reflection;
using MelonLoader;
using MelonLoader.InternalUtils;
using MelonLoader.Utils;
using RainbowAnalytics.Mods.MelonLoader;
using RainbowAnalytics.Mods.Unity;

[assembly: MelonInfo(typeof(RainbowAnalyticsPlugin), "Rainbow Analytics", RainbowAnalyticsPlugin.Version, "Chroma Golem", "https://rainbowanalytics.gg/mods")]
[assembly: MelonGame(null, null)]
[assembly: MelonID("gg.rainbowanalytics")]

namespace RainbowAnalytics.Mods.MelonLoader
{
    /// <summary>
    /// The shared Rainbow Analytics library for MelonLoader. A plugin, so it starts before any mod;
    /// mods that use Rainbow reference UserLibs/RainbowAnalytics.Mods.dll and call
    /// RainbowMod.Register(this, "rbm_..."). It does nothing for any other mod.
    /// </summary>
    public sealed class RainbowAnalyticsPlugin : MelonPlugin
    {
        /// <summary>Keep in step with dotnet/Directory.Build.props (a test checks).</summary>
        public const string Version = "0.1.0";

        public override void OnPreInitialization()
        {
            var host = new MelonLoaderHost(LoggerInstance);
            MelonLogger.ErrorCallbackHandler += OnError;
            // Unity's own log: exceptions thrown inside game code that a mod patched
            if (!UnityHooks.OnLog(OnUnityLog)) LoggerInstance.Msg("Unity's log isn't available here; errors MelonLoader logs are still reported.");
            MelonBase.OnMelonRegistered.Subscribe(_ => RainbowModCore.ModListChanged());
            RainbowModCore.Start(host);
        }

        public override void OnApplicationQuit() => RainbowModCore.Quit();

        private static void OnError(string section, string message)
        {
            if (section == "Rainbow Analytics") return;
            RainbowModCore.ReportLog(message, null, section);
        }

        // LogType: 0 Error, 4 Exception
        private static void OnUnityLog(string message, string stackTrace, int type)
        {
            if (type == 0 || type == 4) RainbowModCore.ReportLog(message, stackTrace, null);
        }
    }

    /// <summary>
    /// What MelonLoader tells the core: the game, the melons it registered, and the player's switches
    /// in UserData/MelonPreferences.cfg under [RainbowAnalytics].
    /// </summary>
    internal sealed class MelonLoaderHost : IRainbowModHost
    {
        private readonly MelonLogger.Instance _log;
        private readonly MelonPreferences_Entry<bool> _crashReports;
        private readonly MelonPreferences_Entry<bool> _usageEvents;
        private readonly MelonPreferences_Entry<string> _mode;
        private readonly MelonPreferences_Entry<bool> _development;
        private readonly RainbowModSettings _settings = new RainbowModSettings();
        private string _dataFolder;

        public MelonLoaderHost(MelonLogger.Instance log)
        {
            _log = log;
            var category = MelonPreferences.CreateCategory("RainbowAnalytics", "Rainbow Analytics");
            _crashReports = category.CreateEntry("ErrorReports", true, "Error reports",
                "Send error reports for mods that use Rainbow Analytics to their authors. Only errors that run through a mod's own code " +
                "are sent, with the game, loader and mod versions, your mod list, your OS and a random install id. No names, Steam ids or saves. " +
                "false turns everything off.");
            _usageEvents = category.CreateEntry("UsageEvents", true, "Usage events",
                "Also send the anonymous usage events those mods record (settings chosen, features used). Needs ErrorReports.");
            _mode = category.CreateEntry("Mode", DefaultMode, "Mode",
                "Notice: send, with a one-time notice in the console. Ask: send nothing (MelonLoader has no in-game prompt to ask with).");
            _development = category.CreateEntry("DevelopmentData", false, "Development data",
                "For mod authors: mark this machine's events as development data, kept out of your mod's reports.");
        }

        private static string DefaultMode =>
#if RAINBOW_ASK_DEFAULT
            "Ask";
#else
            "Notice";
#endif

        public string StackKey => "melonloader";
        public string Loader => "melonloader";

        // BuildInfo.Version is a const: read the running MelonLoader's, not the one this was compiled against
        public string LoaderVersion => typeof(MelonBase).Assembly.GetType("MelonLoader.BuildInfo")?.GetField("Version")?.GetValue(null) as string ?? "";

        public string HostGame => HostGames.SlugFor(UnityInformationHandler.GameName);
        public string HostGameVersion => UnityInformationHandler.GameVersion ?? "";

        public string DataFolder
        {
            get
            {
                if (_dataFolder != null) return _dataFolder;
                string root = UnityHooks.PersistentDataPath;
                if (string.IsNullOrEmpty(root)) root = MelonEnvironment.UserDataDirectory;
                _dataFolder = Path.Combine(root, "RainbowAnalytics");
                return _dataFolder;
            }
        }

        public bool IsDevelopment => _development.Value || Debugger.IsAttached || UnityHooks.IsDebugBuild ||
                                     Environment.GetEnvironmentVariable("RAINBOW_DEVELOPMENT") == "1";

        public RainbowModSettings Settings
        {
            get
            {
                _settings.CrashReports = _crashReports.Value;
                _settings.UsageEvents = _usageEvents.Value;
                _settings.Mode = string.Equals(_mode.Value, "Ask", StringComparison.OrdinalIgnoreCase) ? RainbowConsentMode.Ask : RainbowConsentMode.Notice;
                return _settings;
            }
        }

        public IReadOnlyList<LoadedMod> LoadedMods() => MelonBase.RegisteredMelons.Where(m => m?.Info != null).Select(ToMod).ToList();

        public LoadedMod ModFor(object mod)
        {
            if (mod is MelonBase melon) return ToMod(melon);
            if (mod is string id) return LoadedMods().FirstOrDefault(m => string.Equals(m.Id, id, StringComparison.OrdinalIgnoreCase));
            var assembly = mod as Assembly ?? (mod as Type)?.Assembly ?? mod?.GetType().Assembly;
            var owner = MelonBase.RegisteredMelons.FirstOrDefault(m => AssemblyOf(m) == assembly);
            return owner == null ? null : ToMod(owner);
        }

        private static LoadedMod ToMod(MelonBase melon)
        {
            var mod = new LoadedMod
            {
                // MelonID when the author set one, else "Author-Name" like Thunderstore package names
                Id = !string.IsNullOrEmpty(melon.ID) ? melon.ID : (string.IsNullOrEmpty(melon.Info.Author) ? melon.Info.Name : melon.Info.Author + "-" + melon.Info.Name),
                Name = melon.Info.Name,
                Version = melon.Info.Version,
                // MelonLogger names each melon's lines after it
                LogSource = melon.Info.Name,
            };
            var assembly = AssemblyOf(melon);
            if (assembly != null) mod.Assemblies.Add(assembly);
            // By reflection: naming Harmony's type would bind this dll to one Harmony build
            try
            {
                object harmony = typeof(MelonBase).GetProperty("HarmonyInstance")?.GetValue(melon, null);
                if (harmony?.GetType().GetProperty("Id")?.GetValue(harmony, null) is string harmonyId) mod.HarmonyIds.Add(harmonyId);
            }
            catch (Exception) { }
            return mod;
        }

        private static Assembly AssemblyOf(MelonBase melon)
        {
            try { return melon.MelonAssembly?.Assembly ?? melon.GetType().Assembly; }
            catch (Exception) { return null; }
        }

        public void ShowNotice(string title, string text) =>
            _log.Msg(title + ": " + text + " To turn it off, set ErrorReports = false under [RainbowAnalytics] in UserData/MelonPreferences.cfg.");

        public void AskToSend(RainbowAskRequest request, Action<RainbowAskAnswer> answer)
        {
            _log.Msg(request.Question + " " + request.Details + " To send reports, set Mode = \"Notice\" under [RainbowAnalytics] in UserData/MelonPreferences.cfg.");
            answer(RainbowAskAnswer.No);
        }

        public void Log(RainbowLogLevel level, string text)
        {
            switch (level)
            {
                case RainbowLogLevel.Error: _log.Error(text); break;
                case RainbowLogLevel.Warning: _log.Warning(text); break;
                default: _log.Msg(text); break;
            }
        }
    }
}
