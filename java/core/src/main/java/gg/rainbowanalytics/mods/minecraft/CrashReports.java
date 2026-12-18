package gg.rainbowanalytics.mods.minecraft;

import java.io.IOException;
import java.nio.charset.StandardCharsets;
import java.nio.file.Files;
import java.nio.file.Path;
import java.util.ArrayList;
import java.util.Comparator;
import java.util.List;
import java.util.stream.Stream;

/**
 * Reads the crash reports Minecraft writes to crash-reports/crash-*.txt. When the game crashes it
 * writes one and exits, so the library looks for new ones as the game shuts down and again at the
 * next launch. Only the parts needed to group and attribute the crash are kept: the description,
 * the exception with its stack, the thread and the "Mixins in stacktrace" lines. The rest of the
 * report (system details, world and player details) is never read into an event.
 */
public final class CrashReports {
    public static final int MAX_FRAMES = 60;

    /**
     * @param attributionText the stack and Mixin lines, the only text used to find the mods involved
     * @param stack           the exception and its frames, as sent in the error's message
     */
    public record Crash(Path file, long timeMillis, String description, String thread, String stack, String attributionText,
                        String gameVersion) {}

    private CrashReports() {}

    /** New reports, oldest first, at most {@code max} of the most recent. */
    public static List<Crash> newSince(Path dir, long sinceMillis, int max) {
        if (dir == null || !Files.isDirectory(dir)) return List.of();
        List<Path> files = new ArrayList<>();
        try (Stream<Path> list = Files.list(dir)) {
            list.filter(p -> {
                String name = p.getFileName().toString();
                return name.startsWith("crash-") && name.endsWith(".txt") && modified(p) > sinceMillis;
            }).forEach(files::add);
        } catch (IOException | RuntimeException e) {
            return List.of();
        }
        files.sort(Comparator.comparingLong(CrashReports::modified));
        if (files.size() > max) files = files.subList(files.size() - max, files.size());
        List<Crash> out = new ArrayList<>();
        for (Path file : files) {
            try {
                if (Files.size(file) > 4 * 1024 * 1024) continue;
                Crash crash = parse(file, modified(file), Files.readString(file, StandardCharsets.UTF_8));
                if (crash != null) out.add(crash);
            } catch (IOException | RuntimeException ignored) {
                // Unreadable report: skip it
            }
        }
        return out;
    }

    public static long modified(Path p) {
        try {
            return Files.getLastModifiedTime(p).toMillis();
        } catch (IOException e) {
            return 0;
        }
    }

    public static Crash parse(Path file, long timeMillis, String text) {
        if (!text.contains("---- Minecraft Crash Report ----")) return null;
        String[] lines = text.split("\\R", -1);
        String description = "";
        String thread = "";
        String gameVersion = "";
        StringBuilder stack = new StringBuilder();
        StringBuilder attribution = new StringBuilder();
        int frames = 0;
        int i = 0;
        // Header up to the description, then the exception block until the first blank line
        for (; i < lines.length; i++) {
            if (lines[i].startsWith("Description: ")) {
                description = lines[i].substring("Description: ".length()).strip();
                i++;
                break;
            }
        }
        while (i < lines.length && lines[i].isBlank()) i++;
        for (; i < lines.length && !lines[i].isBlank(); i++) {
            String line = lines[i];
            attribution.append(line).append('\n');
            boolean isFrame = line.stripLeading().startsWith("at ");
            if (isFrame && ++frames > MAX_FRAMES) continue;
            if (line.stripLeading().startsWith("...") && frames > MAX_FRAMES) continue;
            stack.append(line.replace("\t", "    ")).append('\n');
        }
        if (frames > MAX_FRAMES) stack.append("    ... ").append(frames - MAX_FRAMES).append(" more frames\n");
        // The detailed sections: the head's thread, Mixin lines and the game version only
        boolean inMixins = false;
        for (; i < lines.length; i++) {
            String line = lines[i];
            String trimmed = line.strip();
            if (trimmed.startsWith("Thread: ") && thread.isEmpty()) thread = trimmed.substring("Thread: ".length());
            if (trimmed.startsWith("Minecraft Version: ") && gameVersion.isEmpty()) {
                gameVersion = trimmed.substring("Minecraft Version: ".length());
            }
            if (trimmed.equalsIgnoreCase("Mixins in Stacktrace:") || trimmed.equalsIgnoreCase("Mixins in stack:")) {
                inMixins = true;
                continue;
            }
            if (inMixins) {
                if (trimmed.isEmpty() || trimmed.startsWith("--") || trimmed.startsWith("Stacktrace:")) {
                    inMixins = false;
                } else {
                    attribution.append(line).append('\n');
                }
            }
        }
        if (stack.length() == 0) return null;
        return new Crash(file, timeMillis, description, thread, stack.toString().stripTrailing(), attribution.toString(), gameVersion);
    }
}
