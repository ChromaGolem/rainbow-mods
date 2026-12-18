using System;
using System.Collections.Concurrent;
using System.IO;
using RainbowAnalytics.Mods;
using TaleWorlds.MountAndBlade;

namespace RainbowAnalytics.Bannerlord
{
    /// <summary>
    /// The Rainbow Analytics module. On its own it sends nothing: other modules list it in their
    /// SubModule.xml DependedModules and call RainbowMod.Register(this, "rbm_...") in their
    /// OnSubModuleLoad, and Rainbow reports the crashes and errors that run through their code to their
    /// authors, as the player's settings allow.
    /// </summary>
    public sealed class RainbowSubModule : MBSubModuleBase
    {
        private static readonly ConcurrentQueue<Action> MainThread = new ConcurrentQueue<Action>();
        private static bool _screenReady;

        internal static BannerlordSettings Settings { get; private set; }

        protected override void OnSubModuleLoad()
        {
            base.OnSubModuleLoad();
            try
            {
                string folder = Path.Combine(BannerlordHost.ConfigsFolder, "RainbowAnalytics");
                Settings = new BannerlordSettings(folder);
                RainbowModCore.Start(new BannerlordHost(folder, Settings, MainThread.Enqueue));
                // A crash in Bannerlord is an exception escaping into the engine. Watch the entry points it
                // escapes through; the core keeps the ones that run through a registered mod's code.
                CrashHooks.OnException = CrashHooks.ReportCrash;
                int watched = CrashHooks.Install(CrashHooks.FindEntryPoints(), text => TaleWorlds.Library.Debug.Print("[Rainbow Analytics] " + text));
                if (watched == 0) TaleWorlds.Library.Debug.Print("[Rainbow Analytics] Harmony isn't loaded, so only unhandled exceptions are reported. Install Harmony (Bannerlord.Harmony) for full crash reports.");
            }
            catch (Exception e)
            {
                TaleWorlds.Library.Debug.Print("[Rainbow Analytics] Couldn't start, so it stays off: " + e.Message);
            }
        }

        protected override void OnBeforeInitialModuleScreenSetAsRoot()
        {
            base.OnBeforeInitialModuleScreenSetAsRoot();
            // Every module has loaded by the main menu: the list the core sends is final
            _screenReady = true;
            RainbowModCore.ModListChanged();
        }

        protected override void OnApplicationTick(float dt)
        {
            base.OnApplicationTick(dt);
            // Dialogs wait for the main menu, then show one per tick
            if (!_screenReady || !MainThread.TryDequeue(out Action action)) return;
            try { action(); }
            catch (Exception e) { TaleWorlds.Library.Debug.Print("[Rainbow Analytics] Couldn't show a dialog: " + e.Message); }
        }

        protected override void OnSubModuleUnloaded()
        {
            RainbowModCore.Quit();
            base.OnSubModuleUnloaded();
        }
    }
}
