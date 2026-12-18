using Verse;

namespace RainbowAnalytics.RimWorld
{
    /// <summary>The player's switches, in Options > Mod settings > Rainbow Analytics (saved by RimWorld in Config/).</summary>
    public sealed class RainbowSettings : ModSettings
    {
#if RAINBOW_ASK_DEFAULT
        internal const bool AskByDefault = true;
#else
        internal const bool AskByDefault = false;
#endif
        public bool crashReports = true;
        public bool usageEvents = true;
        public bool askBeforeSending = AskByDefault;

        public override void ExposeData()
        {
            base.ExposeData();
            Scribe_Values.Look(ref crashReports, "crashReports", true);
            Scribe_Values.Look(ref usageEvents, "usageEvents", true);
            Scribe_Values.Look(ref askBeforeSending, "askBeforeSending", AskByDefault);
        }
    }
}
