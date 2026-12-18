using System;
using RainbowAnalytics.Mods;
using RimWorld;
using Verse;

namespace BetterBeds
{
    public class BetterBedsSettings : ModSettings
    {
        public bool doubleComfort = true;
        public override void ExposeData() => Scribe_Values.Look(ref doubleComfort, "doubleComfort", true);
    }

    /// <summary>Registers with Rainbow in the Mod constructor, the first code RimWorld runs for a mod.</summary>
    public class BetterBedsMod : Mod
    {
        public static RainbowMod Rainbow;

        public BetterBedsMod(ModContentPack content) : base(content)
        {
            Rainbow = RainbowMod.Register(this, "rbm_00000000000000000000000000000000");
            var settings = GetSettings<BetterBedsSettings>();
            Rainbow.Event(settings.doubleComfort ? "config:double_comfort:on" : "config:double_comfort:off");
        }
    }

    public static class BedComfort
    {
        public static float For(Thing bed)
        {
            try
            {
                return bed.GetStatValue(StatDefOf.Comfort);
            }
            catch (Exception ex)
            {
                // A red error: Rainbow sees it on its own because this mod's code is in the stack.
                Log.Error("[Better Beds] Couldn't read comfort for " + bed + ": " + ex);
                BetterBedsMod.Rainbow.Breadcrumb("Comfort lookup failed for " + bed.def.defName);
                return 0f;
            }
        }
    }
}
