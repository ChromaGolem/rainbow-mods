using RainbowAnalytics.Mods;
using TaleWorlds.CampaignSystem;
using TaleWorlds.Core;
using TaleWorlds.MountAndBlade;

namespace ExampleRainbowMod
{
    /// <summary>What a module adds to use Rainbow Analytics: one line in OnSubModuleLoad, events optional.</summary>
    public class SubModule : MBSubModuleBase
    {
        internal static RainbowMod Rainbow;

        protected override void OnSubModuleLoad()
        {
            base.OnSubModuleLoad();
            // The key from your mod's settings on rainbowanalytics.gg. It can only send, so it's safe to ship.
            Rainbow = RainbowMod.Register(this, "rbm_0123456789abcdef0123456789abcdef");
        }

        protected override void OnGameStart(Game game, IGameStarter gameStarter)
        {
            base.OnGameStart(game, gameStarter);
            // Optional: which kind of game people play with your mod
            Rainbow.Event(game.GameType is Campaign ? "game_start:campaign" : "game_start:other");
            Rainbow.Breadcrumb("Game started: " + game.GameType?.GetType().Name);
        }
    }
}
