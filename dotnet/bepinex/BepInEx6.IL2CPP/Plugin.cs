using BepInEx;
using BepInEx.Unity.IL2CPP;
using RainbowAnalytics.Mods.Unity;

namespace RainbowAnalytics.Mods.BepInEx
{
    /// <summary>
    /// The shared Rainbow Analytics library plugin for IL2CPP games. Mods that use Rainbow depend on it
    /// ([BepInDependency("gg.rainbowanalytics")]) and call RainbowMod.Register(this, "rbm_...").
    /// IL2CPP plugins can't draw IMGUI without per-game interop, so the notice goes to the BepInEx console and log.
    /// </summary>
    [BepInPlugin(BepInExHost.Guid, BepInExHost.Name, RainbowPluginInfo.Version)]
    public sealed class RainbowAnalyticsPlugin : BasePlugin
    {
        public override void Load()
        {
            var host = new BepInExHost(Config, Log);
            global::BepInEx.Logging.Logger.Listeners.Add(new RainbowLogListener());
            RainbowModCore.Start(host);
            if (!UnityHooks.OnQuitting(RainbowModCore.Quit))
                Log.LogInfo("Couldn't hook Application.quitting; the last events of a session go out on the next launch.");
        }

        public override bool Unload()
        {
            RainbowModCore.Shutdown();
            return true;
        }
    }
}
