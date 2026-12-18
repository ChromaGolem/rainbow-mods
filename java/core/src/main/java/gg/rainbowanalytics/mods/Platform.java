package gg.rainbowanalytics.mods;

import java.nio.file.Path;
import java.util.List;
import java.util.Optional;

/**
 * What a loader adapter (Fabric, NeoForge, Hytale) tells the shared core about the game it runs in.
 * Mod authors never implement this; the Rainbow Analytics library mod for their loader does.
 */
public interface Platform {
    /** Slug of the game being modded: "minecraft", "hytale". */
    String hostGame();

    String hostGameVersion();

    /** "fabric", "neoforge", "hytale". */
    String loader();

    String loaderVersion();

    /** The stack key in sdk_version ("rainbow-fabric 0.1.0"). */
    String sdkKey();

    /** Every loaded top-level mod, this library included. Builtins such as "java" are left out. */
    List<LoadedMod> loadedMods();

    default Optional<LoadedMod> mod(String id) {
        return loadedMods().stream().filter(m -> m.id().equals(id)).findFirst();
    }

    /** Folder that holds the player-facing rainbow-analytics.toml (the loader's normal config folder). */
    Path configDir();

    /** Folder for the queue, install id and other state the player never needs to touch. */
    Path dataDir();

    /** A dev run (the mod author's IDE or dev environment): its data goes to Development data. */
    boolean development();

    /** "client" or "server". */
    String side();

    /** Folder the game writes crash reports to, scanned at launch and exit; null when there is none. */
    default Path crashReportDir() {
        return null;
    }

    /** Whether a person can answer an in-game prompt here (a client), rather than only a console. */
    default boolean interactive() {
        return "client".equals(side());
    }

    /** Words to scrub from anything sent, such as the signed-in player's name. Paths are scrubbed anyway. */
    default java.util.Collection<String> privateWords() {
        return List.of();
    }

    void log(boolean warning, String message);
}
