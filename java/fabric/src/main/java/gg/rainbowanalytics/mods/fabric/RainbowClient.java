package gg.rainbowanalytics.mods.fabric;

import net.fabricmc.api.ClientModInitializer;
import net.fabricmc.loader.api.FabricLoader;

/** Client side: shows the one-time notice (or the question, in ask mode) on the title screen. */
public final class RainbowClient implements ClientModInitializer {
    @Override
    public void onInitializeClient() {
        try {
            if (FabricLoader.getInstance().isModLoaded("fabric-screen-api-v1")) {
                TitleScreenPrompt.register();
            } else {
                FabricPlatform.LOG.info("Rainbow Analytics: install Fabric API to see its notice in game; "
                        + "the settings are in config/rainbow-analytics.toml.");
            }
        } catch (Throwable t) {
            FabricPlatform.LOG.warn("Rainbow Analytics couldn't set up its in-game notice.", t);
        }
    }
}
