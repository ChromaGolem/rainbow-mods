package gg.rainbowanalytics.mods.neoforge;

import gg.rainbowanalytics.mods.internal.Core;
import org.apache.logging.log4j.Level;
import org.apache.logging.log4j.LogManager;
import org.apache.logging.log4j.core.LogEvent;
import org.apache.logging.log4j.core.LoggerContext;
import org.apache.logging.log4j.core.appender.AbstractAppender;
import org.apache.logging.log4j.core.config.Property;

/**
 * Exceptions a mod catches and logs at ERROR without crashing (the "quiet failures"). Minecraft logs
 * through Log4j, so a small appender on the root logger sees them; the core only sends the ones with
 * a registered mod's code in the stack. FATAL records and the game's own crash lines are skipped:
 * those become a crash report, which is read separately.
 */
final class LoggedErrors extends AbstractAppender {
    private LoggedErrors() {
        super("RainbowAnalytics", null, null, true, Property.EMPTY_ARRAY);
    }

    static void install() {
        try {
            if (!(LogManager.getContext(false) instanceof LoggerContext context)) return;
            LoggedErrors appender = new LoggedErrors();
            appender.start();
            context.getConfiguration().getRootLogger().addAppender(appender, Level.ERROR, null);
            context.updateLoggers();
        } catch (Throwable t) {
            NeoForgePlatform.LOG.debug("Rainbow Analytics: not watching logged errors", t);
        }
    }

    @Override
    public void append(LogEvent event) {
        try {
            Throwable thrown = event.getThrown();
            if (thrown == null || event.getLevel() != Level.ERROR) return;
            String logger = event.getLoggerName() == null ? "" : event.getLoggerName();
            if (logger.startsWith("Rainbow Analytics")) return;
            String message = event.getMessage() == null ? "" : event.getMessage().getFormattedMessage();
            if (message.contains("Encountered an unexpected exception") || message.contains("Reported exception thrown")
                    || message.contains("crash report")) return;
            Core.reportUnhandled(thrown, event.getThreadName(), "logged");
        } catch (Throwable ignored) {
            // Never break logging
        }
    }
}
