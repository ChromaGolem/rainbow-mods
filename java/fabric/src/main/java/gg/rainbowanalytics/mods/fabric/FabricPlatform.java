package gg.rainbowanalytics.mods.fabric;

import gg.rainbowanalytics.mods.LoadedMod;
import gg.rainbowanalytics.mods.Platform;
import net.fabricmc.api.EnvType;
import net.fabricmc.loader.api.FabricLoader;
import net.fabricmc.loader.api.ModContainer;
import net.fabricmc.loader.api.metadata.ModOrigin;
import org.slf4j.Logger;
import org.slf4j.LoggerFactory;

import java.nio.file.Path;
import java.util.ArrayList;
import java.util.Collection;
import java.util.List;
import java.util.Optional;
import java.util.concurrent.CopyOnWriteArrayList;

/** What Fabric Loader knows about this game: only loader APIs, no Minecraft classes, so it runs at preLaunch. */
final class FabricPlatform implements Platform {
    static final Logger LOG = LoggerFactory.getLogger("Rainbow Analytics");
    static final List<String> PRIVATE_WORDS = new CopyOnWriteArrayList<>();

    private final FabricLoader loader = FabricLoader.getInstance();
    private volatile List<LoadedMod> mods;

    @Override public String hostGame() { return "minecraft"; }

    @Override public String hostGameVersion() { return version("minecraft"); }

    @Override public String loader() { return "fabric"; }

    @Override public String loaderVersion() { return version("fabricloader"); }

    @Override public String sdkKey() { return "fabric"; }

    private String version(String id) {
        return loader.getModContainer(id).map(c -> c.getMetadata().getVersion().getFriendlyString()).orElse("");
    }

    @Override
    public List<LoadedMod> loadedMods() {
        List<LoadedMod> cached = mods;
        if (cached != null) return cached;
        List<LoadedMod> out = new ArrayList<>();
        for (ModContainer c : loader.getAllMods()) {
            // Fabric API's modules and other jar-in-jar libraries live inside a parent mod: list the parent only
            if (c.getContainingMod().isPresent()) continue;
            String id = c.getMetadata().getId();
            if (id.equals("java")) continue;
            out.add(new LoadedMod(id, c.getMetadata().getVersion().getFriendlyString(), roots(c)));
        }
        mods = List.copyOf(out);
        return mods;
    }

    @Override
    public Optional<LoadedMod> mod(String id) {
        for (LoadedMod m : loadedMods()) if (m.id().equals(id)) return Optional.of(m);
        // A registered mod shipped inside another mod's jar
        return loader.getModContainer(id).map(c -> new LoadedMod(id, c.getMetadata().getVersion().getFriendlyString(), roots(c)));
    }

    private static List<Path> roots(ModContainer c) {
        try {
            if (c.getOrigin().getKind() == ModOrigin.Kind.PATH) return c.getOrigin().getPaths();
        } catch (RuntimeException ignored) {
            // Nested origin: fall back to the mod's root paths
        }
        return c.getRootPaths();
    }

    @Override public Path configDir() { return loader.getConfigDir(); }

    @Override public Path dataDir() { return loader.getGameDir().resolve("rainbow-analytics"); }

    @Override public boolean development() { return loader.isDevelopmentEnvironment(); }

    @Override public String side() { return loader.getEnvironmentType() == EnvType.CLIENT ? "client" : "server"; }

    @Override public Path crashReportDir() { return loader.getGameDir().resolve("crash-reports"); }

    @Override public Collection<String> privateWords() { return PRIVATE_WORDS; }

    @Override
    public void log(boolean warning, String message) {
        if (warning) LOG.warn(message); else LOG.info(message);
    }
}
