using System;
using System.Linq;
using RainbowAnalytics.Mods;
using UnityEngine;
using Verse;

namespace RainbowAnalytics.RimWorld
{
    /// <summary>
    /// The Rainbow Analytics RimWorld mod. On its own it sends nothing: other mods register with
    /// their mod keys (RainbowMod.Register(this, "rbm_...") in their Mod constructor), and Rainbow
    /// reports their red errors to their authors, as the player's settings allow.
    /// </summary>
    public sealed class RainbowAnalyticsMod : Mod
    {
        private readonly RainbowSettings _settings;
        private readonly RainbowModSettings _core = new RainbowModSettings();

        public RainbowAnalyticsMod(ModContentPack content) : base(content)
        {
            _settings = GetSettings<RainbowSettings>();
            Apply();
            try
            {
                RainbowModCore.Start(new RimWorldHost(_core));
                // Every red error RimWorld shows also goes to Unity's log, with the stack that logged
                // it (Verse.Log.Error and Unity's own exceptions alike). The core keeps the ones whose
                // stack or patches belong to a registered mod and drops the rest on this machine.
                Application.logMessageReceivedThreaded += OnUnityLog;
                LongEventHandler.ExecuteWhenFinished(() =>
                {
                    MainThread.Start();
                    RainbowModCore.ModListChanged();
                });
            }
            catch (Exception ex)
            {
                Log.Warning("[Rainbow Analytics] Couldn't start, so it will stay off: " + ex.Message);
            }
        }

        private static void OnUnityLog(string condition, string stackTrace, LogType type)
        {
            if (type != LogType.Error && type != LogType.Exception && type != LogType.Assert)
                return;
            try
            {
                RainbowModCore.ReportLog(condition, stackTrace, RimWorldHost.ModMentionedIn(condition));
            }
            catch (Exception)
            {
                // never let error reporting throw inside Unity's logger
            }
        }

        private void Apply()
        {
            _core.CrashReports = _settings.crashReports;
            _core.UsageEvents = _settings.usageEvents;
            _core.Mode = _settings.askBeforeSending ? RainbowConsentMode.Ask : RainbowConsentMode.Notice;
        }

        public override string SettingsCategory() => "Rainbow Analytics";

        public override void DoSettingsWindowContents(Rect inRect)
        {
            var list = new Listing_Standard();
            list.Begin(inRect);
            list.Label("RainbowAnalytics_SettingsIntro".Translate());
            list.Gap();
            list.CheckboxLabeled("RainbowAnalytics_CrashReports".Translate(), ref _settings.crashReports, "RainbowAnalytics_CrashReportsTip".Translate());
            list.CheckboxLabeled("RainbowAnalytics_UsageEvents".Translate(), ref _settings.usageEvents, "RainbowAnalytics_UsageEventsTip".Translate());
            list.CheckboxLabeled("RainbowAnalytics_Ask".Translate(), ref _settings.askBeforeSending, "RainbowAnalytics_AskTip".Translate());
            list.Gap();
            string[] users = RainbowModCore.RegisteredMods.ToArray();
            list.Label(users.Length == 0
                ? "RainbowAnalytics_UsedByNone".Translate()
                : "RainbowAnalytics_UsedBy".Translate(string.Join(", ", users)));
            list.End();
            Apply();
        }

        public override void WriteSettings()
        {
            base.WriteSettings();
            Apply();
        }
    }
}
