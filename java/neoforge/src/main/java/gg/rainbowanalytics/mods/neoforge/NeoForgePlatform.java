package gg.rainbowanalytics.mods.neoforge;

import gg.rainbowanalytics.mods.LoadedMod;
import gg.rainbowanalytics.mods.Platform;
import net.neoforged.fml.ModList;
import net.neoforged.fml.loading.FMLEnvironment;
import net.neoforged.fml.loading.FMLPaths;
import net.neoforged.neoforgespi.language.IModInfo;
import org.slf4j.Logger;
import org.slf4j.LoggerFactory;

import java.lang.reflect.Field;
import java.lang.reflect.Method;
import java.nio.file.Path;
import java.util.ArrayList;
import java.util.Collection;
import java.util.List;
import java.util.concurrent.CopyOnWriteArrayList;

/** What NeoForge's mod list and paths say about this game. */
final class NeoForgePlatform implements Platform {
    static final Logger LOG = LoggerFactory.getLogger("Rainbow Analytics");
    static final List<String> PRIVATE_WORDS = new CopyOnWriteArrayList<>();

    private volatile List<LoadedMod> mods;

    @Override public String hostGame() { return "minecraft"; }

    @Override public String hostGameVersion() { return version("minecraft"); }

    @Override public String loader() { return "neoforge"; }

    @Override public String loaderVersion() { return version("neoforge"); }

    @Override public String sdkKey() { return "neoforge"; }

    private static String version(String id) {
        return ModList.get().getModContainerById(id).map(c -> c.getModInfo().getVersion().toString()).orElse("");
    }

    @Override
    public List<LoadedMod> loadedMods() {
        List<LoadedMod> cached = mods;
        if (cached != null) return cached;
        List<LoadedMod> out = new ArrayList<>();
        for (IModInfo info : ModList.get().getMods()) {
            List<Path> roots = new ArrayList<>();
            try {
                roots.add(info.getOwningFile().getFile().getFilePath());
            } catch (RuntimeException ignored) {
                // No file (the game itself): no code roots
            }
            out.add(new LoadedMod(info.getModId(), info.getVersion().toString(), roots));
        }
        mods = List.copyOf(out);
        return mods;
    }

    @Override public Path configDir() { return FMLPaths.CONFIGDIR.get(); }

    @Override public Path dataDir() { return FMLPaths.GAMEDIR.get().resolve("rainbow-analytics"); }

    @Override public boolean development() { return !production(); }

    @Override public String side() { return client() ? "client" : "server"; }

    @Override public Path crashReportDir() { return FMLPaths.GAMEDIR.get().resolve("crash-reports"); }

    @Override public Collection<String> privateWords() { return PRIVATE_WORDS; }

    @Override
    public void log(boolean warning, String message) {
        if (warning) LOG.warn(message); else LOG.info(message);
    }

    // FMLEnvironment has moved between fields and methods across NeoForge versions; read either.

    static boolean production() {
        Object v = read("isProduction", "production");
        return !(v instanceof Boolean b) || b;
    }

    static boolean client() {
        Object v = read("getDist", "dist");
        return v != null && v.toString().equals("CLIENT");
    }

    private static Object read(String method, String field) {
        try {
            Method m = FMLEnvironment.class.getMethod(method);
            return m.invoke(null);
        } catch (ReflectiveOperationException | RuntimeException ignored) {
            // Older or newer FML: try the field
        }
        try {
            Field f = FMLEnvironment.class.getField(field);
            return f.get(null);
        } catch (ReflectiveOperationException | RuntimeException e) {
            return null;
        }
    }
}
