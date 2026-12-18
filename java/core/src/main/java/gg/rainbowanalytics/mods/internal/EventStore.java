package gg.rainbowanalytics.mods.internal;

import java.io.IOException;
import java.nio.charset.StandardCharsets;
import java.nio.file.Files;
import java.nio.file.Path;
import java.nio.file.StandardCopyOption;
import java.nio.file.StandardOpenOption;
import java.util.ArrayList;
import java.util.List;

/**
 * One mod's events on disk, one JSON object per line, so nothing is lost when the game closes or
 * crashes before they're sent. Bounded: the oldest lines go first. Only the sender thread touches it.
 */
public final class EventStore {
    public static final int MAX_EVENTS = 500;

    private final Path file;

    public EventStore(Path dir, String modId) {
        this.file = dir.resolve(safe(modId) + ".jsonl");
    }

    static String safe(String id) {
        return id.replaceAll("[^A-Za-z0-9_.-]", "_");
    }

    public synchronized void append(List<String> lines) {
        if (lines.isEmpty()) return;
        try {
            Files.createDirectories(file.getParent());
            List<String> all = read();
            all.addAll(lines);
            if (all.size() > MAX_EVENTS) {
                all = new ArrayList<>(all.subList(all.size() - MAX_EVENTS, all.size()));
                write(all);
            } else {
                Files.write(file, lines, StandardCharsets.UTF_8, StandardOpenOption.CREATE, StandardOpenOption.APPEND);
            }
        } catch (IOException | RuntimeException ignored) {
            // Disk trouble only costs these events
        }
    }

    public synchronized List<String> read() {
        if (!Files.isRegularFile(file)) return new ArrayList<>();
        try {
            List<String> out = new ArrayList<>();
            for (String line : Files.readAllLines(file, StandardCharsets.UTF_8)) {
                // A line cut off by a crash mid-write is dropped
                if (line.startsWith("{") && line.endsWith("}")) out.add(line);
            }
            return out;
        } catch (IOException | RuntimeException e) {
            return new ArrayList<>();
        }
    }

    /** Drops the first n lines (they were delivered). */
    public synchronized void drop(int n) {
        List<String> all = read();
        write(n >= all.size() ? List.of() : all.subList(n, all.size()));
    }

    public synchronized void clear() {
        try {
            Files.deleteIfExists(file);
        } catch (IOException ignored) {
            // Left for next time
        }
    }

    public synchronized int size() {
        return read().size();
    }

    private void write(List<String> lines) {
        try {
            if (lines.isEmpty()) {
                Files.deleteIfExists(file);
                return;
            }
            Path tmp = file.resolveSibling(file.getFileName() + ".tmp");
            Files.write(tmp, lines, StandardCharsets.UTF_8);
            Files.move(tmp, file, StandardCopyOption.REPLACE_EXISTING);
        } catch (IOException | RuntimeException ignored) {
            // Next attempt resends: the server dedupes on event_uuid
        }
    }
}
