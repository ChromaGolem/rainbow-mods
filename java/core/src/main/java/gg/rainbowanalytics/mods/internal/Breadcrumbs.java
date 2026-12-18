package gg.rainbowanalytics.mods.internal;

import java.util.ArrayDeque;
import java.util.ArrayList;
import java.util.Deque;
import java.util.LinkedHashMap;
import java.util.List;
import java.util.Map;

/** A mod's last notes before an error, sent with the error ("breadcrumbs" in the collector). */
public final class Breadcrumbs {
    public static final int MAX = 50;
    public static final int MAX_MESSAGE = 500;
    private static final long MAX_AGE_MS = 6L * 60 * 60 * 1000;

    private record Crumb(String type, String level, String message, String category, long at) {}

    private final Deque<Crumb> crumbs = new ArrayDeque<>();

    public synchronized void add(String type, String level, String message, String category) {
        if (message == null || message.isBlank()) return;
        crumbs.addLast(new Crumb(type, level, Text.cap(message.strip(), MAX_MESSAGE), category, System.currentTimeMillis()));
        while (crumbs.size() > MAX) crumbs.removeFirst();
    }

    /** Oldest first, each timed in milliseconds before now; null when there are none. */
    public synchronized List<Map<String, Object>> snapshot(java.util.Collection<String> privateWords) {
        if (crumbs.isEmpty()) return null;
        long now = System.currentTimeMillis();
        List<Map<String, Object>> out = new ArrayList<>();
        for (Crumb c : crumbs) {
            long ago = Math.max(0, now - c.at);
            if (ago > MAX_AGE_MS) continue;
            Map<String, Object> m = new LinkedHashMap<>();
            m.put("type", c.type);
            m.put("level", c.level);
            m.put("message", Text.scrub(c.message, privateWords));
            if (c.category != null && !c.category.isBlank()) m.put("category", Text.cap(c.category.strip(), 64));
            m.put("ago_ms", ago);
            out.add(m);
        }
        return out.isEmpty() ? null : out;
    }
}
