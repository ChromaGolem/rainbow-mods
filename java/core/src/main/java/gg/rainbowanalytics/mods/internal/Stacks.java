package gg.rainbowanalytics.mods.internal;

import java.util.Collections;
import java.util.IdentityHashMap;
import java.util.Set;

/** Formats a throwable the way Java prints it, capped, for an error event's message. */
public final class Stacks {
    static final int MAX_FRAMES = 40;
    static final int MAX_CAUSE_FRAMES = 15;
    static final int MAX_CAUSES = 5;

    private Stacks() {}

    public static String format(Throwable error) {
        StringBuilder out = new StringBuilder(1024);
        Set<Throwable> seen = Collections.newSetFromMap(new IdentityHashMap<>());
        append(out, error, "", MAX_FRAMES, seen, 0);
        return out.toString().stripTrailing();
    }

    private static void append(StringBuilder out, Throwable t, String prefix, int maxFrames, Set<Throwable> seen, int depth) {
        if (t == null || depth > MAX_CAUSES) return;
        if (!seen.add(t)) {
            out.append(prefix).append("[circular reference: ").append(t).append("]\n");
            return;
        }
        out.append(prefix).append(t).append('\n');
        StackTraceElement[] frames = t.getStackTrace();
        int n = Math.min(frames.length, maxFrames);
        for (int i = 0; i < n; i++) out.append("    at ").append(frames[i]).append('\n');
        if (frames.length > n) out.append("    ... ").append(frames.length - n).append(" more\n");
        for (Throwable s : t.getSuppressed()) append(out, s, "Suppressed: ", MAX_CAUSE_FRAMES, seen, depth + 1);
        append(out, t.getCause(), "Caused by: ", MAX_CAUSE_FRAMES, seen, depth + 1);
    }
}
