using System.ComponentModel;
using RainbowAnalytics.Mods;
using Terraria.ModLoader.Config;

namespace RainbowAnalytics
{
    /// <summary>
    /// The player's switches, in Settings > Mod Configuration > Rainbow Analytics. Client side: each
    /// player decides for their own machine, and a server's choice never overrides it.
    /// </summary>
    public sealed class RainbowConfig : ModConfig
    {
#if RAINBOW_ASK_DEFAULT
        internal const bool AskByDefault = true;
#else
        internal const bool AskByDefault = false;
#endif
        public override ConfigScope Mode => ConfigScope.ClientSide;

        [Header("WhatGetsSent")]
        [DefaultValue(true)]
        public bool CrashReports;

        [DefaultValue(true)]
        public bool UsageEvents;

        [DefaultValue(AskByDefault)]
        public bool AskBeforeSending;

        /// <summary>Called when the config loads and whenever the player saves it.</summary>
        public override void OnChanged() => Apply(RainbowAnalytics.Settings);

        internal void Apply(RainbowModSettings settings)
        {
            settings.CrashReports = CrashReports;
            settings.UsageEvents = UsageEvents;
            settings.Mode = AskBeforeSending ? RainbowConsentMode.Ask : RainbowConsentMode.Notice;
        }
    }
}
