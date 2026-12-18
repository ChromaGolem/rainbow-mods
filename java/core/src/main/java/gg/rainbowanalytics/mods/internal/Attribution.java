package gg.rainbowanalytics.mods.internal;

import gg.rainbowanalytics.mods.LoadedMod;

import java.io.IOException;
import java.nio.file.FileSystem;
import java.nio.file.FileSystems;
import java.nio.file.Files;
import java.nio.file.Path;
import java.util.ArrayList;
import java.util.Collection;
import java.util.LinkedHashSet;
import java.util.List;
import java.util.Locale;
import java.util.Map;
import java.util.Set;
import java.util.concurrent.ConcurrentHashMap;
import java.util.regex.Matcher;
import java.util.regex.Pattern;
import java.util.stream.Stream;

/**
 * Works out which registered mods' code is in a stack trace. An error goes to a mod only when
 * one of these holds, and errors that touch no registered mod never leave the player's machine:
 * <ul>
 *   <li>a frame's class is in a package that ships in the mod's jar;</li>
 *   <li>a frame is a Mixin handler the mod injected (Fabric and NeoForge name them
 *       {@code handler$zza000$modid$method});</li>
 *   <li>a crash report line names the mod's jar ({@code ~[modjar.jar:?]}) or says
 *       "from mod modid" in its Mixins-in-stack section.</li>
 * </ul>
 */
public final class Attribution {
    /** Packages that belong to the game, the loaders or the JDK, never to one mod. */
    private static final List<String> SHARED_PREFIXES = List.of(
            "java.", "javax.", "jdk.", "sun.", "com.sun.", "kotlin.", "scala.", "org.slf4j.", "org.apache.", "com.google.",
            "io.netty.", "it.unimi.", "org.lwjgl.", "com.mojang.", "net.minecraft.", "net.fabricmc.", "net.neoforged.",
            "net.minecraftforge.", "cpw.mods.", "org.spongepowered.", "org.objectweb.", "com.llamalad7.mixinextras.",
            "com.hypixel.", "gg.rainbowanalytics.");
    private static final Pattern MIXIN_HANDLER = Pattern.compile("^[a-zA-Z]+\\$[a-z0-9]{6}\\$([a-z][a-z0-9_-]*)\\$");
    private static final Pattern FRAME_LINE = Pattern.compile("^\\s*at\\s+(?:[\\w.@$-]*/)*([\\w.$]+)\\.([\\w$<>-]+)\\(([^)]*)\\)(.*)$");
    private static final Pattern JAR_HINT = Pattern.compile("[\\[~]([^\\[\\]%:!/\\\\]+\\.jar)");
    private static final Pattern FROM_MOD = Pattern.compile("from mod ([a-z][a-z0-9_.-]*)");

    private final Map<String, Set<String>> packages = new ConcurrentHashMap<>();
    private final Map<String, Set<String>> jarNames = new ConcurrentHashMap<>();

    /** Learns which packages and jar names belong to a registered mod. Reads its jars: call off the game thread. */
    public void index(LoadedMod mod) {
        Set<String> pkgs = new LinkedHashSet<>();
        Set<String> jars = new LinkedHashSet<>();
        for (Path root : mod.codeRoots()) {
            try {
                if (Files.isDirectory(root)) {
                    collect(root, pkgs);
                } else if (Files.isRegularFile(root)) {
                    jars.add(root.getFileName().toString().toLowerCase(Locale.ROOT));
                    try (FileSystem zip = FileSystems.newFileSystem(root, (ClassLoader) null)) {
                        for (Path top : zip.getRootDirectories()) collect(top, pkgs);
                    }
                }
            } catch (IOException | RuntimeException ignored) {
                // An unreadable jar only means fewer frames can be attributed
            }
        }
        packages.put(mod.id(), pkgs);
        jarNames.put(mod.id(), jars);
    }

    /** For tests and adapters that already know a mod's packages. */
    public void index(String modId, Collection<String> pkgs, Collection<String> jars) {
        packages.put(modId, new LinkedHashSet<>(pkgs));
        Set<String> lower = new LinkedHashSet<>();
        for (String jar : jars) lower.add(jar.toLowerCase(Locale.ROOT));
        jarNames.put(modId, lower);
    }

    public boolean knows(String modId) {
        return packages.containsKey(modId);
    }

    private static void collect(Path root, Set<String> out) throws IOException {
        try (Stream<Path> files = Files.walk(root)) {
            files.filter(p -> p.toString().endsWith(".class")).forEach(p -> {
                Path parent = root.relativize(p).getParent();
                if (parent == null) return;
                String pkg = parent.toString().replace('\\', '.').replace('/', '.');
                if (pkg.startsWith("META-INF")) return;
                if (!isShared(pkg + ".")) out.add(pkg);
            });
        }
    }

    static boolean isShared(String className) {
        for (String prefix : SHARED_PREFIXES) {
            if (className.startsWith(prefix)) return true;
        }
        return false;
    }

    /** Registered mods whose code is in this throwable's stack (its causes and suppressed ones too). */
    public Set<String> owners(Throwable error) {
        Set<String> owners = new LinkedHashSet<>();
        Set<Throwable> seen = java.util.Collections.newSetFromMap(new java.util.IdentityHashMap<>());
        walk(error, owners, seen);
        return owners;
    }

    private void walk(Throwable t, Set<String> owners, Set<Throwable> seen) {
        if (t == null || !seen.add(t) || seen.size() > 20) return;
        for (StackTraceElement frame : t.getStackTrace()) frameOwners(frame.getClassName(), frame.getMethodName(), "", owners);
        walk(t.getCause(), owners, seen);
        for (Throwable s : t.getSuppressed()) walk(s, owners, seen);
    }

    /** Registered mods named by a crash report's text: its stack frames, jar hints and Mixin lines. */
    public Set<String> owners(String reportText) {
        Set<String> owners = new LinkedHashSet<>();
        for (String line : reportText.split("\\R")) {
            Matcher frame = FRAME_LINE.matcher(line);
            if (frame.find()) {
                frameOwners(frame.group(1), frame.group(2), frame.group(4), owners);
                continue;
            }
            Matcher from = FROM_MOD.matcher(line);
            while (from.find()) {
                if (packages.containsKey(from.group(1))) owners.add(from.group(1));
            }
        }
        return owners;
    }

    private void frameOwners(String className, String method, String trailer, Set<String> owners) {
        Matcher mixin = MIXIN_HANDLER.matcher(method);
        if (mixin.find() && packages.containsKey(mixin.group(1))) owners.add(mixin.group(1));
        if (!isShared(className)) {
            int dot = className.lastIndexOf('.');
            String pkg = dot < 0 ? "" : className.substring(0, dot);
            for (Map.Entry<String, Set<String>> entry : packages.entrySet()) {
                if (entry.getValue().contains(pkg)) owners.add(entry.getKey());
            }
        }
        if (!trailer.isEmpty()) {
            Matcher jar = JAR_HINT.matcher(trailer);
            while (jar.find()) {
                String name = jar.group(1).toLowerCase(Locale.ROOT);
                for (Map.Entry<String, Set<String>> entry : jarNames.entrySet()) {
                    if (entry.getValue().contains(name)) owners.add(entry.getKey());
                }
            }
        }
    }

    /** All the registered mods this index knows, for tests. */
    public List<String> mods() {
        return new ArrayList<>(packages.keySet());
    }
}
