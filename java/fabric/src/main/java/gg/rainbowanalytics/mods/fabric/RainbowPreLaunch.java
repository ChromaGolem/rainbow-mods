package gg.rainbowanalytics.mods.fabric;

import gg.rainbowanalytics.mods.internal.Core;
import gg.rainbowanalytics.mods.internal.Distribution;
import net.fabricmc.loader.api.entrypoint.PreLaunchEntrypoint;

/**
 * Starts the shared runtime before any mod's initializer runs, so a crash during mod loading is
 * already covered. Touches no Minecraft classes (preLaunch rule).
 */
public final class RainbowPreLaunch implements PreLaunchEntrypoint {
    @Override
    public void onPreLaunch() {
        try {
            Core.start(new FabricPlatform(), Distribution.defaultMode(RainbowPreLaunch.class));
            LoggedErrors.install();
        } catch (Throwable t) {
            FabricPlatform.LOG.warn("Rainbow Analytics couldn't start; nothing will be sent.", t);
        }
    }
}
