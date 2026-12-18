package gg.rainbowanalytics.mods.internal;

import java.io.IOException;
import java.nio.charset.StandardCharsets;
import java.nio.file.Files;
import java.nio.file.Path;
import java.util.ArrayList;
import java.util.Collection;
import java.util.LinkedHashMap;
import java.util.List;
import java.util.Map;

/**
 * The player's switches, in rainbow-analytics.toml in the loader's normal config folder. A flat
 * TOML file so it reads the same in Fabric's and NeoForge's config folders and on a Hytale server.
 * The library rewrites it at launch (keeping the player's values) so the comments always list the
 * mods that use it.
 */
public final class Settings {
    public static final String FILE = "rainbow-analytics.toml";

    public enum Mode { NOTICE, ASK }

    /** null means "not answered yet": on in notice mode, held back in ask mode. */
    public Boolean crashReports;
    public Boolean usageStats;
    public Mode mode;
    public final Map<String, Boolean> mods = new LinkedHashMap<>();

    private final Path file;

    private Settings(Path file, Mode defaultMode) {
        this.file = file;
        this.mode = defaultMode;
    }

    public static Settings load(Path configDir, Mode defaultMode) {
        Settings s = new Settings(configDir.resolve(FILE), defaultMode);
        if (!Files.isRegularFile(s.file)) return s;
        try {
            String section = "";
            for (String raw : Files.readAllLines(s.file, StandardCharsets.UTF_8)) {
                String line = raw.strip();
                int hash = line.indexOf('#');
                if (hash >= 0 && !line.startsWith("\"")) line = line.substring(0, hash).strip();
                if (line.isEmpty()) continue;
                if (line.startsWith("[") && line.endsWith("]")) {
                    section = line.substring(1, line.length() - 1).strip();
                    continue;
                }
                int eq = line.indexOf('=');
                if (eq < 0) continue;
                String key = unquote(line.substring(0, eq).strip());
                String value = unquote(line.substring(eq + 1).strip());
                if (section.equals("mods")) {
                    Boolean b = bool(value);
                    if (b != null) s.mods.put(key, b);
                } else if (section.isEmpty()) {
                    switch (key) {
                        case "crash_reports" -> s.crashReports = bool(value);
                        case "usage_stats" -> s.usageStats = bool(value);
                        case "consent" -> {
                            if (value.equalsIgnoreCase("ask")) s.mode = Mode.ASK;
                            if (value.equalsIgnoreCase("notice")) s.mode = Mode.NOTICE;
                        }
                        default -> { }
                    }
                }
            }
        } catch (IOException | RuntimeException ignored) {
            // A broken file keeps the defaults and is rewritten
        }
        return s;
    }

    private static String unquote(String v) {
        if (v.length() >= 2 && (v.startsWith("\"") && v.endsWith("\"") || v.startsWith("'") && v.endsWith("'"))) {
            return v.substring(1, v.length() - 1);
        }
        return v;
    }

    private static Boolean bool(String v) {
        if (v.equalsIgnoreCase("true")) return Boolean.TRUE;
        if (v.equalsIgnoreCase("false")) return Boolean.FALSE;
        return null;
    }

    public boolean modAllowed(String modId) {
        return !Boolean.FALSE.equals(mods.get(modId));
    }

    /** Writes the file back with the mods that use Rainbow listed, keeping every value the player set. */
    public void save(Collection<String> modNames, String hostGame) {
        List<String> out = new ArrayList<>();
        out.add("# Rainbow Analytics: crash reports and usage stats for the mods you have that use it.");
        out.add("# Mod authors add it so they can see where their mod crashes and which features people use.");
        out.add("#");
        out.add("# What is sent, only for the mods listed below: the error and its stack trace when one of");
        out.add("# their mods is in it, which features and settings get used, the " + hostGame + " and loader");
        out.add("# versions, your other mods' ids and versions (to spot conflicts), your operating system,");
        out.add("# and a random id made for this install. Never your username, account, worlds, saves or chat,");
        out.add("# and your name is removed from file paths in stack traces.");
        out.add("# Source code and details: https://rainbowanalytics.gg/mods/privacy");
        out.add("#");
        out.add("# Mods using Rainbow Analytics here:");
        if (modNames.isEmpty()) out.add("#   (none yet)");
        for (String name : modNames) out.add("#   " + name);
        out.add("");
        out.add("# Send crash reports to the authors of those mods. true, false, or leave unset to use the consent mode.");
        out.add(line("crash_reports", crashReports));
        out.add("");
        out.add("# Send usage stats (which features and settings are used). Turn off on its own if you like.");
        out.add(line("usage_stats", usageStats));
        out.add("");
        out.add("# \"notice\": on, with a one-time notice. \"ask\": nothing is sent until you say yes.");
        out.add("consent = \"" + (mode == Mode.ASK ? "ask" : "notice") + "\"");
        out.add("");
        out.add("# Turn Rainbow off for one mod: add a line such as  examplemod = false");
        out.add("[mods]");
        for (Map.Entry<String, Boolean> e : mods.entrySet()) out.add(quoteKey(e.getKey()) + " = " + e.getValue());
        try {
            Files.createDirectories(file.getParent());
            Path tmp = file.resolveSibling(FILE + ".tmp");
            Files.write(tmp, out, StandardCharsets.UTF_8);
            Files.move(tmp, file, java.nio.file.StandardCopyOption.REPLACE_EXISTING);
        } catch (IOException | RuntimeException ignored) {
            // A read-only config folder: the values still apply for this run
        }
    }

    private static String line(String key, Boolean value) {
        return value == null ? "# " + key + " = true" : key + " = " + value;
    }

    private static String quoteKey(String key) {
        return key.matches("[A-Za-z0-9_-]+") ? key : "\"" + key.replace("\"", "") + "\"";
    }

    public Path file() {
        return file;
    }
}
