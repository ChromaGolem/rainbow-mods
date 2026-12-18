package gg.rainbowanalytics.mods.hytale;

import com.hypixel.hytale.server.core.plugin.PluginBase;
import com.hypixel.hytale.server.core.plugin.PluginManager;
import gg.rainbowanalytics.mods.LoadedMod;
import gg.rainbowanalytics.mods.Platform;

import java.lang.reflect.Field;
import java.nio.file.Path;
import java.util.ArrayList;
import java.util.List;
import java.util.logging.Level;
import java.util.logging.Logger;

/**
 * What the Hytale server says about itself and its plugins. Hytale plugins run on the server only,
 * so the "install" is the server: its install id, and a console notice instead of an in-game one.
 * Version getters are read reflectively so small API renames during Hytale's early access only cost
 * a field, never the plugin.
 */
final class HytalePlatform implements Platform {
    static final Logger LOG = Logger.getLogger("RainbowAnalytics");

    private final Path folder;
    private volatile List<LoadedMod> mods;

    HytalePlatform(Path folder) {
        this.folder = folder;
    }

    @Override public String hostGame() { return "hytale"; }

    @Override
    public String hostGameVersion() {
        Object v = staticField("com.hypixel.hytale.common.plugin.PluginManifest", "CORE_VERSION");
        return v == null ? "" : v.toString();
    }

    @Override public String loader() { return "hytale"; }

    @Override public String loaderVersion() { return hostGameVersion(); }

    @Override public String sdkKey() { return "hytale"; }

    @Override
    public List<LoadedMod> loadedMods() {
        List<LoadedMod> cached = mods;
        if (cached != null) return cached;
        List<LoadedMod> out = new ArrayList<>();
        try {
            for (PluginBase plugin : PluginManager.get().getPlugins()) {
                String id = String.valueOf(plugin.getIdentifier());
                String version = String.valueOf(Reflect.call(plugin.getManifest(), "getVersion"));
                List<Path> roots = new ArrayList<>();
                if (Reflect.call(plugin, "getFile") instanceof Path file) roots.add(file);
                out.add(new LoadedMod(id, "null".equals(version) ? "" : version, roots));
            }
        } catch (RuntimeException e) {
            log(true, "Rainbow Analytics couldn't read the plugin list: " + e);
        }
        mods = List.copyOf(out);
        return mods;
    }

    /** Plugins can register after the list was first read (Hytale loads them in stages). */
    void refresh() {
        mods = null;
    }

    @Override public Path configDir() { return folder; }

    @Override public Path dataDir() { return folder.resolve("data"); }

    @Override public boolean development() { return false; }

    @Override public String side() { return "server"; }

    @Override
    public void log(boolean warning, String message) {
        LOG.log(warning ? Level.WARNING : Level.INFO, message);
    }

    private static Object staticField(String className, String field) {
        try {
            Field f = Class.forName(className).getField(field);
            return f.get(null);
        } catch (ReflectiveOperationException | RuntimeException | LinkageError e) {
            return null;
        }
    }
}
