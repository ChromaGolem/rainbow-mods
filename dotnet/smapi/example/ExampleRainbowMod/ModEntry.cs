using System;
using StardewModdingAPI;
using StardewModdingAPI.Events;
using YourModNamespace;

namespace BetterKegs
{
    internal sealed class ModConfig
    {
        public bool FasterKegs { get; set; } = true;
    }

    /// <summary>A mod that reports its errors and one usage count with Rainbow, if Rainbow is installed.</summary>
    public sealed class ModEntry : Mod
    {
        private IRainbowAnalyticsApi rainbow;
        private ModConfig config;

        public override void Entry(IModHelper helper)
        {
            config = helper.ReadConfig<ModConfig>();
            helper.Events.GameLoop.GameLaunched += OnGameLaunched;
            helper.Events.GameLoop.DayStarted += OnDayStarted;
        }

        private void OnGameLaunched(object sender, GameLaunchedEventArgs e)
        {
            // null when the player doesn't have Rainbow Analytics: the mod works the same without it
            rainbow = Helper.ModRegistry.GetApi<IRainbowAnalyticsApi>("ChromaGolem.RainbowAnalytics");
            rainbow?.Register("rbm_00000000000000000000000000000000");
            rainbow?.Event(config.FasterKegs ? "config:faster_kegs:on" : "config:faster_kegs:off");
        }

        private void OnDayStarted(object sender, DayStartedEventArgs e)
        {
            rainbow?.Breadcrumb("Day started");
            try
            {
                UpdateKegs();
            }
            catch (Exception ex)
            {
                // Logged as usual; Rainbow sees ERROR lines from this mod on its own, so there's no
                // need to also call rainbow.Error here. Use rainbow.Error for problems you don't log.
                Monitor.Log($"Couldn't update kegs: {ex}", LogLevel.Error);
            }
        }

        private void UpdateKegs()
        {
        }
    }
}
