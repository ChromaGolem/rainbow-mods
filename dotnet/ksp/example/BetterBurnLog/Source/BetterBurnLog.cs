using RainbowAnalytics.Mods;
using UnityEngine;

namespace BetterBurnLog
{
    /// <summary>What a KSP mod adds to use Rainbow Analytics: one line when its addon wakes up, events optional.</summary>
    [KSPAddon(KSPAddon.Startup.Instantly, true)]
    public class BetterBurnLogAddon : MonoBehaviour
    {
        internal static RainbowMod Rainbow;

        private void Awake()
        {
            DontDestroyOnLoad(this);
            // The key from your mod's settings on rainbowanalytics.gg. It can only send, so it's safe to ship.
            Rainbow = RainbowMod.Register(this, "rbm_0123456789abcdef0123456789abcdef");
            GameEvents.onGameSceneLoadRequested.Add(scene => Rainbow.Breadcrumb("Scene: " + scene));
        }
    }

    /// <summary>A part module: exceptions it throws in OnUpdate are logged by KSP and reported to this mod's author.</summary>
    public class ModuleBurnLog : PartModule
    {
        public override void OnStart(StartState state)
        {
            // Optional: which parts of your mod people actually use
            if (state != StartState.Editor) BetterBurnLogAddon.Rainbow.Event("part_used:" + part.partInfo.name);
        }
    }
}
