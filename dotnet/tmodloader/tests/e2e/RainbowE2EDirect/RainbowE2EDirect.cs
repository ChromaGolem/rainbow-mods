using System;
using log4net;
using RainbowAnalytics.Mods;
using Terraria.ModLoader;

namespace RainbowE2EDirect
{
    /// <summary>Uses Rainbow's C# API through a direct reference (modReferences = RainbowAnalytics).</summary>
    public class RainbowE2EDirect : Mod
    {
        public override void Load()
        {
            var rb = RainbowMod.Register(this, Environment.GetEnvironmentVariable("RAINBOW_E2E_KEY_DIRECT"),
                new RainbowModOptions { Host = Environment.GetEnvironmentVariable("RAINBOW_HOST") });
            rb.SetDimension(1, "server");
            rb.Event("e2e:direct:loaded");
            rb.Breadcrumb("Loaded the direct e2e mod");
            Logger.Info($"E2E direct active={rb.Active}");

            // Logged by someone else's logger: attributed to this mod only by its code in the stack
            try
            {
                Deep.Explode();
            }
            catch (Exception ex)
            {
                LogManager.GetLogger("SomeOtherLogger").Error("e2e foreign logger", ex);
            }

            // An error with no Rainbow mod in its stack or logger: must stay on this machine
            try
            {
                throw new ArgumentException("e2e unrelated exception");
            }
            catch (Exception ex)
            {
                LogManager.GetLogger("tML").Error("e2e unrelated", WithoutOurFrames(ex));
            }
        }

        private static Exception WithoutOurFrames(Exception ex) => new ArgumentException("e2e unrelated exception");
    }

    internal static class Deep
    {
        public static void Explode() => throw new NullReferenceException("e2e direct mod exception");
    }
}
