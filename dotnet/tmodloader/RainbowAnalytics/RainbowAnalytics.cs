using System;
using RainbowAnalytics.Mods;
using Terraria.ModLoader;

namespace RainbowAnalytics
{
    /// <summary>
    /// The Rainbow Analytics tModLoader mod. On its own it sends nothing: other mods register in their
    /// Load() (Mod.Call or a direct reference), and Rainbow reports their errors to their authors, as
    /// each player's Mod Configuration allows.
    /// </summary>
    public sealed class RainbowAnalytics : Mod
    {
        /// <summary>The player's switches as the core reads them; RainbowConfig.OnChanged keeps them current.</summary>
        internal static readonly RainbowModSettings Settings = new RainbowModSettings();
        internal static TmlHost Host;
        private LogWatcher _logs;

        public override void Load()
        {
            try
            {
                Host = new TmlHost(this, Settings);
                RainbowModCore.Start(Host);
                _logs = LogWatcher.Attach(typeof(Mod).Assembly);
            }
            catch (Exception ex)
            {
                Logger.Warn("Rainbow Analytics couldn't start and will stay off: " + ex.Message);
            }
        }

        public override void PostSetupContent() => RainbowModCore.ModListChanged();

        /// <summary>
        /// tModLoader unloads every mod when the player reloads mods: stop the core's timer, let go of
        /// the log hook, and send what's left, so this assembly can unload and the next load starts clean.
        /// </summary>
        public override void Unload()
        {
            _logs?.Detach();
            _logs = null;
            try
            {
                RainbowModCore.Quit();
                RainbowModCore.Shutdown();
            }
            catch (Exception ex)
            {
                Logger.Warn("Rainbow Analytics didn't shut down cleanly: " + ex.Message);
            }
            Host = null;
        }

        /// <summary>
        /// The weak-reference API, so a mod works with or without Rainbow installed:
        /// <code>
        /// if (ModLoader.TryGetMod("RainbowAnalytics", out Mod rainbow))
        ///     rainbow.Call("Register", this, "rbm_...");
        /// rainbow?.Call("Event", this, "config:hard_mode");
        /// </code>
        /// See ModCalls for every call.
        /// </summary>
        public override object Call(params object[] args) => ModCalls.Handle(args, Logger);
    }
}
