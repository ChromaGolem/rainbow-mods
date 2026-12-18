using System;
using Terraria.ModLoader;

namespace RainbowE2E
{
    /// <summary>Uses Rainbow through Mod.Call (weak reference), as most mods will.</summary>
    public class RainbowE2E : Mod
    {
        public override void Load()
        {
            string key = Environment.GetEnvironmentVariable("RAINBOW_E2E_KEY_CALL");
            string host = Environment.GetEnvironmentVariable("RAINBOW_HOST");
            if (!ModLoader.TryGetMod("RainbowAnalytics", out Mod rainbow))
            {
                Logger.Info("E2E rainbow missing");
                return;
            }
            bool registered = (bool)rainbow.Call("Register", this, key, host);
            rainbow.Call("Event", this, "e2e:call:loaded", 3);
            rainbow.Call("Breadcrumb", this, "Loaded the Call e2e mod");
            rainbow.Call("Progression", this, "complete", "bosses", "eye_of_cthulhu", null, 7);
            bool wrong = (bool)rainbow.Call("NoSuchCall", this);
            Logger.Info($"E2E call registered={registered} unknown_call={wrong}");
            try
            {
                Explode();
            }
            catch (Exception ex)
            {
                // A mod logging its own caught exception: Rainbow sees it through tModLoader's log
                Logger.Error("e2e call mod failed", ex);
            }
        }

        private static void Explode() => throw new InvalidOperationException("e2e call mod exception");
    }
}
