using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Reflection;
using RainbowAnalytics.Mods;
using UnityEngine;

namespace RainbowAnalytics.KSP
{
    /// <summary>What the shared mod core needs to know about Kerbal Space Program and its GameData folder.</summary>
    internal sealed class KspHost : IRainbowModHost
    {
        private readonly KspSettings _settings;
        private readonly Action<Action> _onMainThread;
        private List<LoadedMod> _mods;

        public KspHost(string dataFolder, KspSettings settings, Action<Action> onMainThread)
        {
            DataFolder = dataFolder;
            _settings = settings;
            _onMainThread = onMainThread;
        }

        internal static string GameData => Path.Combine(KSPUtil.ApplicationRootPath, "GameData");

        public string StackKey => "ksp";
        public string HostGame => "kerbal-space-program";
        public string DataFolder { get; }
        public RainbowModSettings Settings => _settings.Core;

        /// <summary>"1.12.5": Versioning's numbers, as KSP's main menu shows them.</summary>
        public string HostGameVersion
        {
            get
            {
                try { return Versioning.version_major + "." + Versioning.version_minor + "." + Versioning.Revision; }
                catch (Exception) { return ""; }
            }
        }

        // KSP loads plugins itself; Module Manager, Harmony and the rest show up in the mod list with their versions
        public string Loader => "ksp";
        public string LoaderVersion => HostGameVersion;

        /// <summary>The author's own install: a debugger attached, developmentData = True in the cfg, or RAINBOW_ENVIRONMENT=development.</summary>
        public bool IsDevelopment =>
            Debugger.IsAttached || _settings.Development ||
            string.Equals(Environment.GetEnvironmentVariable("RAINBOW_ENVIRONMENT"), "development", StringComparison.OrdinalIgnoreCase);

        public IReadOnlyList<LoadedMod> LoadedMods()
        {
            var plugins = new List<KeyValuePair<Assembly, string>>();
            foreach (AssemblyLoader.LoadedAssembly loaded in AssemblyLoader.loadedAssemblies)
                if (loaded?.assembly != null) plugins.Add(new KeyValuePair<Assembly, string>(loaded.assembly, loaded.path));
            _mods = GameDataIndex.Build(GameData, plugins, HostGameVersion);
            return _mods;
        }

        internal List<LoadedMod> Mods => _mods ?? (List<LoadedMod>)LoadedMods();

        public LoadedMod ModFor(object mod) => GameDataIndex.Find(Mods, mod) ?? GameDataIndex.Find((List<LoadedMod>)LoadedMods(), mod);

        public void ShowNotice(string title, string text) => _onMainThread(() =>
            PopupDialog.SpawnPopupDialog(new Vector2(0.5f, 0.5f), new Vector2(0.5f, 0.5f),
                new MultiOptionDialog("RainbowAnalyticsNotice",
                    text + "\n\nYou can turn it off any time from the Rainbow Analytics button on the Space Center toolbar.",
                    title, HighLogic.UISkin,
                    new DialogGUIButton("OK", () => { }, true),
                    new DialogGUIButton("Turn off", () => _settings.Set("sendCrashReports", false), true)),
                false, HighLogic.UISkin, true, ""));

        public void AskToSend(RainbowAskRequest request, Action<RainbowAskAnswer> answer) => _onMainThread(() =>
            PopupDialog.SpawnPopupDialog(new Vector2(0.5f, 0.5f), new Vector2(0.5f, 0.5f),
                new MultiOptionDialog("RainbowAnalyticsAsk",
                    request.Question + "\n\n" + request.Summary + "\n\n" + request.Details,
                    "Rainbow Analytics", HighLogic.UISkin,
                    new DialogGUIButton("Send", () => answer(RainbowAskAnswer.Yes), true),
                    new DialogGUIButton("Always send", () => answer(RainbowAskAnswer.Always), true),
                    new DialogGUIButton("Don't send", () => answer(RainbowAskAnswer.No), true)),
                false, HighLogic.UISkin, true, ""));

        public void Log(RainbowLogLevel level, string text)
        {
            // Never Debug.LogError: Rainbow's own problems must not look like a mod's error in KSP.log
            if (level == RainbowLogLevel.Info) UnityEngine.Debug.Log("[Rainbow Analytics] " + text);
            else UnityEngine.Debug.LogWarning("[Rainbow Analytics] " + text);
        }
    }
}
