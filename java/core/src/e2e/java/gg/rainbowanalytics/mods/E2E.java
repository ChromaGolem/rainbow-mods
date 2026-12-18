package gg.rainbowanalytics.mods;

import gg.rainbowanalytics.mods.internal.Core;
import gg.rainbowanalytics.mods.internal.Settings;

import java.io.InputStream;
import java.nio.file.Files;
import java.nio.file.Path;
import java.util.ArrayList;
import java.util.Collection;
import java.util.List;
import java.util.Map;
import java.util.jar.JarEntry;
import java.util.jar.JarOutputStream;

/**
 * End-to-end run of the core against the real Rails collector (tests/e2e.sh starts it). Plays a
 * Fabric-like launch: a registered mod with its jar, events, a reported error, an uncaught exception
 * from the mod's code, an unrelated one that must stay local, a crash report from the "last run", then
 * a clean exit. Prints the install id for the Rails check.
 *
 * Args: mode (full|dev). Env: RAINBOW_HOST, RAINBOW_KEY, RAINBOW_SIGNING_KEY.
 */
public final class E2E {
    public static void main(String[] args) throws Exception {
        String mode = args.length > 0 ? args[0] : "full";
        Path root = Files.createTempDirectory("rainbow-mods-e2e");
        Path jar = root.resolve("mods/examplemod-1.2.0.jar");
        Files.createDirectories(jar.getParent());
        try (JarOutputStream out = new JarOutputStream(Files.newOutputStream(jar))) {
            out.putNextEntry(new JarEntry("com/example/mod/ExampleMod.class"));
            out.write(1);
            out.closeEntry();
        }
        Path crashes = Files.createDirectories(root.resolve("crash-reports"));
        try (InputStream in = E2E.class.getClassLoader().getResourceAsStream("crash-reports/crash-fabric.txt")) {
            Files.write(crashes.resolve("crash-2026-12-18_10.00.00-server.txt"), in.readAllBytes());
        }

        System.setProperty("rainbow.host", System.getenv("RAINBOW_HOST"));
        System.setProperty("rainbow.signing_key.examplemod", System.getenv("RAINBOW_SIGNING_KEY"));
        Platform platform = new Platform() {
            @Override public String hostGame() { return "minecraft"; }
            @Override public String hostGameVersion() { return "26.4"; }
            @Override public String loader() { return "fabric"; }
            @Override public String loaderVersion() { return "0.20.1"; }
            @Override public String sdkKey() { return "fabric"; }
            @Override public List<LoadedMod> loadedMods() {
                return List.of(new LoadedMod("examplemod", "1.2.0", List.of(jar)), new LoadedMod("sodium", "0.8.0"),
                        new LoadedMod("minecraft", "26.4"), new LoadedMod("fabricloader", "0.20.1"));
            }
            @Override public Path configDir() { return root.resolve("config"); }
            @Override public Path dataDir() { return root.resolve("rainbow-analytics"); }
            @Override public boolean development() { return mode.equals("dev"); }
            @Override public String side() { return "client"; }
            @Override public Path crashReportDir() { return mode.equals("dev") ? null : crashes; }
            @Override public Collection<String> privateWords() { return List.of("SteveE2E"); }
            @Override public void log(boolean warning, String message) { System.out.println((warning ? "WARN " : "INFO ") + message); }
        };

        RainbowMod mod = RainbowMod.register("examplemod", System.getenv("RAINBOW_KEY"));
        Core core = Core.start(platform, Settings.Mode.NOTICE);
        if (mode.equals("dev")) {
            mod.event("e2e:dev");
        } else {
            mod.dimension(1, "hardcore");
            mod.event("config:hard_mode", 1);
            mod.track("structure_found", Map.of("type", "ancient_city", "depth", -52, "with_elytra", true));
            mod.progression(RainbowMod.Progression.COMPLETE, 300, "chapter1", "the_nether");
            mod.breadcrumb("worldgen", "Loaded 12 custom structures");
            mod.error("e2e reported error for SteveE2E");

            Throwable mine = new IllegalStateException("e2e uncaught from examplemod");
            List<StackTraceElement> frames = new ArrayList<>();
            frames.add(new StackTraceElement("com.example.mod.ExampleMod", "onTick", "ExampleMod.java", 42));
            frames.add(new StackTraceElement("net.minecraft.server.MinecraftServer", "tickServer", "MinecraftServer.java", 900));
            mine.setStackTrace(frames.toArray(new StackTraceElement[0]));
            Thread worker = new Thread(() -> { }, "Worker-Main-3");
            Thread.getDefaultUncaughtExceptionHandler().uncaughtException(worker, mine);

            Throwable notOurs = new IllegalStateException("e2e unrelated must stay local");
            notOurs.setStackTrace(new StackTraceElement[] { new StackTraceElement("org.other.Thing", "run", "Thing.java", 1) });
            Thread.getDefaultUncaughtExceptionHandler().uncaughtException(worker, notOurs);
        }
        core.flushToDiskForTests();
        Thread.sleep(500);
        core.shutdown();
        String installId = Files.readAllLines(root.resolve("rainbow-analytics/state.properties")).stream()
                .filter(l -> l.startsWith("install_id=")).findFirst().orElse("install_id=").substring("install_id=".length());
        List<String> left = new ArrayList<>();
        Path queue = root.resolve("rainbow-analytics/queue/examplemod.jsonl");
        if (Files.exists(queue)) left = Files.readAllLines(queue);
        System.out.println("E2E user_id=" + installId + " queued_left=" + left.size());
    }
}
