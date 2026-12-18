package gg.rainbowanalytics.mods.internal;

import gg.rainbowanalytics.mods.LoadedMod;

import java.nio.charset.StandardCharsets;
import java.security.MessageDigest;
import java.security.NoSuchAlgorithmException;
import java.util.ArrayList;
import java.util.LinkedHashMap;
import java.util.List;
import java.util.Locale;
import java.util.Map;
import java.util.TreeSet;

/** The list of loaded mods sent with session starts, and its hash (see the server wire contract). */
public final class Modpack {
    public static final int MAX_MODS = 500;

    private Modpack() {}

    /** First 16 hex chars of SHA-256 over sorted, deduplicated "lowercase id@version" lines joined by \n. */
    public static String hash(List<LoadedMod> mods) {
        TreeSet<byte[]> lines = new TreeSet<>(Modpack::compareBytes);
        for (LoadedMod mod : mods) {
            lines.add((mod.id().toLowerCase(Locale.ROOT) + "@" + mod.version()).getBytes(StandardCharsets.UTF_8));
        }
        try {
            MessageDigest sha = MessageDigest.getInstance("SHA-256");
            boolean first = true;
            for (byte[] line : lines) {
                if (!first) sha.update((byte) '\n');
                first = false;
                sha.update(line);
            }
            StringBuilder hex = new StringBuilder();
            for (byte b : sha.digest()) hex.append(String.format("%02x", b));
            return hex.substring(0, 16);
        } catch (NoSuchAlgorithmException e) {
            throw new IllegalStateException(e);
        }
    }

    /** The "mods" array: [{"id", "version"}], capped and trimmed to the server's limits. */
    public static List<Map<String, Object>> list(List<LoadedMod> mods) {
        List<Map<String, Object>> out = new ArrayList<>();
        for (LoadedMod mod : mods) {
            if (out.size() >= MAX_MODS) break;
            Map<String, Object> entry = new LinkedHashMap<>();
            entry.put("id", Text.cap(mod.id(), 128));
            entry.put("version", Text.cap(mod.version(), 64));
            out.add(entry);
        }
        return out;
    }

    private static int compareBytes(byte[] a, byte[] b) {
        int n = Math.min(a.length, b.length);
        for (int i = 0; i < n; i++) {
            int c = Integer.compare(a[i] & 0xff, b[i] & 0xff);
            if (c != 0) return c;
        }
        return Integer.compare(a.length, b.length);
    }
}
