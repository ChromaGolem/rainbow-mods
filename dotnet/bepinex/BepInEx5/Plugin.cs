using BepInEx;
using UnityEngine;

namespace RainbowAnalytics.Mods.BepInEx
{
    /// <summary>
    /// The shared Rainbow Analytics library plugin. Mods that use Rainbow depend on it
    /// ([BepInDependency("gg.rainbowanalytics")]) and call RainbowMod.Register(this, "rbm_..."); it does
    /// nothing for any other mod.
    /// </summary>
    [BepInPlugin(BepInExHost.Guid, BepInExHost.Name, RainbowPluginInfo.Version)]
    public sealed class RainbowAnalyticsPlugin : BaseUnityPlugin
    {
        private BepInExHost _host;
        private PlayerPrompt _prompt;

        private void Awake()
        {
            _host = new BepInExHost(Config, Logger);
            _prompt = new PlayerPrompt(_host.TurnOff);
            _host.NoticeUi = _prompt.ShowNotice;
            _host.AskUi = _prompt.Ask;
            global::BepInEx.Logging.Logger.Listeners.Add(new RainbowLogListener());
            RainbowModCore.Start(_host);
        }

        private void OnGUI() => _prompt?.Draw();

        private void OnApplicationQuit() => RainbowModCore.Quit();
    }
}
