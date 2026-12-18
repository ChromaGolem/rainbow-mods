package gg.rainbowanalytics.mods.internal;

import java.io.IOException;
import java.io.InputStream;
import java.io.OutputStream;
import java.nio.file.Files;
import java.nio.file.Path;
import java.nio.file.StandardCopyOption;
import java.util.Properties;
import java.util.UUID;

/** Small state shared by every Rainbow mod in this install: the install id, session counts, what was shown. */
public final class State {
    private final Path file;
    private final Properties props = new Properties();

    public State(Path dataDir) {
        this.file = dataDir.resolve("state.properties");
        if (Files.isRegularFile(file)) {
            try (InputStream in = Files.newInputStream(file)) {
                props.load(in);
            } catch (IOException | RuntimeException ignored) {
                // Start over with a new install id
            }
        }
    }

    /** A random id for this game install, shared by every Rainbow mod here. Never tied to an account. */
    public synchronized String installId() {
        String id = props.getProperty("install_id", "");
        if (!id.matches("[0-9a-f-]{36}")) {
            id = UUID.randomUUID().toString();
            props.setProperty("install_id", id);
            save();
        }
        return id;
    }

    public synchronized String get(String key, String fallback) {
        return props.getProperty(key, fallback);
    }

    public synchronized long getLong(String key, long fallback) {
        try {
            return Long.parseLong(props.getProperty(key, Long.toString(fallback)));
        } catch (NumberFormatException e) {
            return fallback;
        }
    }

    public synchronized void set(String key, String value) {
        props.setProperty(key, value);
    }

    public synchronized long increment(String key) {
        long next = getLong(key, 0) + 1;
        props.setProperty(key, Long.toString(next));
        return next;
    }

    public synchronized void save() {
        try {
            Files.createDirectories(file.getParent());
            Path tmp = file.resolveSibling("state.properties.tmp");
            try (OutputStream out = Files.newOutputStream(tmp)) {
                props.store(out, "Rainbow Analytics state (safe to delete: a new install id is made)");
            }
            Files.move(tmp, file, StandardCopyOption.REPLACE_EXISTING);
        } catch (IOException | RuntimeException ignored) {
            // Read-only folder: the values hold for this run
        }
    }
}
