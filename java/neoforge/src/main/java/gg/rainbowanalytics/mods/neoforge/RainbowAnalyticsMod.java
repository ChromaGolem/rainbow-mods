package gg.rainbowanalytics.mods.neoforge;

import gg.rainbowanalytics.mods.internal.Core;
import gg.rainbowanalytics.mods.internal.Distribution;
import net.neoforged.bus.api.IEventBus;
import net.neoforged.fml.ModContainer;
import net.neoforged.fml.common.Mod;

/** The Rainbow Analytics library mod for NeoForge: starts the shared runtime every Rainbow mod here uses. */
@Mod(RainbowAnalyticsMod.MOD_ID)
public final class RainbowAnalyticsMod {
    public static final String MOD_ID = "rainbow_analytics";

    public RainbowAnalyticsMod(IEventBus modBus, ModContainer container) {
        try {
            Core.start(new NeoForgePlatform(), Distribution.defaultMode(RainbowAnalyticsMod.class));
            LoggedErrors.install();
            if (NeoForgePlatform.client()) ClientPrompt.register();
        } catch (Throwable t) {
            NeoForgePlatform.LOG.warn("Rainbow Analytics couldn't start; nothing will be sent.", t);
        }
    }
}
