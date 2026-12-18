package gg.rainbowanalytics.mods.internal;

import java.util.Locale;
import java.util.regex.Matcher;
import java.util.regex.Pattern;

/** The platform and os_version fields, in the collector's GameAnalytics-style spelling. */
final class Device {
    private static final Pattern VERSION = Pattern.compile("^(\\d+(?:\\.\\d+){0,2})");

    private Device() {}

    static String platform() {
        String os = System.getProperty("os.name", "").toLowerCase(Locale.ROOT);
        if (os.startsWith("windows")) return "windows";
        if (os.startsWith("mac")) return "mac_osx";
        if (os.contains("linux")) return "linux";
        return os.isEmpty() ? "unknown" : os.replaceAll("[^a-z0-9_]", "_");
    }

    static String osVersion() {
        Matcher m = VERSION.matcher(System.getProperty("os.version", ""));
        return platform() + " " + (m.find() ? m.group(1) : "0.0.0");
    }
}
