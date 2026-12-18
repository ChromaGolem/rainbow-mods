namespace RainbowAnalytics.Smapi
{
    /// <summary>
    /// The player's switches, saved in Mods/Rainbow Analytics/config.json like every SMAPI mod's
    /// config, editable in Generic Mod Config Menu or with the "rainbow" console command.
    /// </summary>
    internal sealed class ModConfig
    {
        /// <summary>Send errors from mods that use Rainbow to their authors.</summary>
        public bool CrashReports { get; set; } = true;

        /// <summary>Let mods send usage counts. Off leaves crash reports only.</summary>
        public bool UsageEvents { get; set; } = true;

        /// <summary>
        /// Send nothing until the player says yes; ask on each crash. On by default in the Nexus Mods
        /// build (Nexus asks for opt-in until its staff approve the mod), off in the others.
        /// </summary>
        public bool AskBeforeSending { get; set; } = Distribution.AskByDefault;
    }

    /// <summary>Which site this build is for. Set with -p:RainbowDistribution=nexus|moddrop|curseforge.</summary>
    internal static class Distribution
    {
#if RAINBOW_NOTICE_DEFAULT
        public const bool AskByDefault = false;
#else
        public const bool AskByDefault = true;
#endif
    }
}
