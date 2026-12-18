package gg.rainbowanalytics.mods;

import java.nio.file.Path;
import java.util.List;

/**
 * A mod (or Hytale plugin) the loader has loaded.
 *
 * @param id        the loader's public id ("sodium", "com.example:MyPlugin")
 * @param version   its version string
 * @param codeRoots its jar files or class folders, used to tell which mod's code is in a stack trace
 */
public record LoadedMod(String id, String version, List<Path> codeRoots) {
    public LoadedMod {
        id = id == null ? "" : id;
        version = version == null ? "" : version;
        codeRoots = codeRoots == null ? List.of() : List.copyOf(codeRoots);
    }

    public LoadedMod(String id, String version) {
        this(id, version, List.of());
    }
}
