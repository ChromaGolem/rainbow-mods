package gg.rainbowanalytics.mods.internal;

import java.util.regex.Matcher;
import java.util.regex.Pattern;

/** String helpers: length caps and scrubbing people's names out of file paths. */
public final class Text {
    private static final Pattern USER_DIR = Pattern.compile(
            "(?i)((?:[A-Z]:)?[\\\\/](?:Users|home|Documents and Settings)[\\\\/])([^\\\\/:*?\"<>|\\s]+)");

    private Text() {}

    public static String cap(String s, int max) {
        if (s == null) return "";
        return s.length() <= max ? s : s.substring(0, max);
    }

    /**
     * Replaces the player's home folder and user name in paths with placeholders, so a stack
     * trace like "C:\Users\alex\AppData\Roaming\.minecraft\mods" never carries "alex".
     */
    public static String scrub(String s) {
        return scrub(s, java.util.List.of());
    }

    /** As {@link #scrub(String)}, also replacing each of {@code words} (a player name, say) on its own. */
    public static String scrub(String s, java.util.Collection<String> words) {
        if (s == null || s.isEmpty()) return s == null ? "" : s;
        String home = System.getProperty("user.home", "");
        if (home.length() > 3) {
            s = s.replace(home, "~");
            s = s.replace(home.replace('\\', '/'), "~");
        }
        Matcher m = USER_DIR.matcher(s);
        s = m.replaceAll(r -> Matcher.quoteReplacement(r.group(1) + "<user>"));
        for (String word : words) {
            if (word != null && word.length() >= 3) {
                s = s.replaceAll("(?<![A-Za-z0-9_])" + Pattern.quote(word) + "(?![A-Za-z0-9_])", "<player>");
            }
        }
        return s;
    }
}
