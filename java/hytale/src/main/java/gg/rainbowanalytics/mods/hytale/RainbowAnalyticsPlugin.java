package gg.rainbowanalytics.mods.hytale;

import com.hypixel.hytale.server.core.plugin.JavaPlugin;
import com.hypixel.hytale.server.core.plugin.JavaPluginInit;
import gg.rainbowanalytics.mods.internal.Core;
import gg.rainbowanalytics.mods.internal.Distribution;

import java.util.logging.Handler;
import java.util.logging.Level;
import java.util.logging.LogRecord;
import java.util.logging.Logger;

/**
 * The Rainbow Analytics plugin for Hytale servers. Plugins that use Rainbow list it under
 * Dependencies in their manifest.json, so it is set up first; they call
 * {@code RainbowMod.register("Group:Name", "rbm_...")} in their own setup().
 *
 * <p>Besides uncaught exceptions, it watches the server log for SEVERE records that carry an
 * exception (the server logs a plugin's failing event handler or command that way) and reports
 * those whose stack holds a registered plugin's code.
 */
public final class RainbowAnalyticsPlugin extends JavaPlugin {
    private Core core;
    private HytalePlatform platform;
    private Handler logWatcher;

    public RainbowAnalyticsPlugin(JavaPluginInit init) {
        super(init);
    }

    @Override
    protected void setup() {
        try {
            platform = new HytalePlatform(getDataDirectory());
            core = Core.start(platform, Distribution.defaultMode(RainbowAnalyticsPlugin.class));
            logWatcher = new SevereLogWatcher();
            Logger.getLogger("").addHandler(logWatcher);
        } catch (Throwable t) {
            HytalePlatform.LOG.log(Level.WARNING, "Rainbow Analytics couldn't start; nothing will be sent.", t);
        }
    }

    @Override
    protected void start() {
        // Every plugin is set up by now: read the full plugin list for the mods array
        if (platform != null) platform.refresh();
    }

    @Override
    protected void shutdown() {
        try {
            if (logWatcher != null) Logger.getLogger("").removeHandler(logWatcher);
            if (core != null) core.shutdown();
        } catch (Throwable ignored) {
            // Never hold up the server stopping
        }
    }

    static final class SevereLogWatcher extends Handler {
        @Override
        public void publish(LogRecord record) {
            if (record == null || record.getThrown() == null || record.getLevel().intValue() < Level.SEVERE.intValue()) return;
            if (record.getLoggerName() != null && record.getLoggerName().startsWith("RainbowAnalytics")) return;
            try {
                Core.reportUnhandled(record.getThrown(), Thread.currentThread().getName(), "logged");
            } catch (Throwable ignored) {
                // Never break logging
            }
        }

        @Override public void flush() { }

        @Override public void close() { }
    }
}
