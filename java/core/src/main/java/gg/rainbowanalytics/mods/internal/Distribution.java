package gg.rainbowanalytics.mods.internal;

import java.io.InputStream;
import java.util.Properties;

/**
 * Which consent mode this build of the library starts in, from rainbow-distribution.properties in
 * its jar. Builds for Modrinth, CurseForge, Thunderstore and Steam Workshop say "notice"; a build for a
 * site that wants players asked first (Nexus Mods, until its staff approve otherwise) says "ask".
 * The player's own consent = line in rainbow-analytics.toml always wins.
 */
public final class Distribution {
    private Distribution() {}

    public static Settings.Mode defaultMode(Class<?> anchor) {
        try (InputStream in = anchor.getResourceAsStream("/rainbow-distribution.properties")) {
            if (in == null) return Settings.Mode.NOTICE;
            Properties p = new Properties();
            p.load(in);
            return "ask".equalsIgnoreCase(p.getProperty("consent", "notice").strip()) ? Settings.Mode.ASK : Settings.Mode.NOTICE;
        } catch (Exception e) {
            return Settings.Mode.NOTICE;
        }
    }
}
