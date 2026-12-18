package gg.rainbowanalytics.mods.internal;

import gg.rainbowanalytics.mods.LoadedMod;
import gg.rainbowanalytics.mods.minecraft.CrashReports;
import org.junit.jupiter.api.Test;
import org.junit.jupiter.api.io.TempDir;

import java.io.IOException;
import java.io.InputStream;
import java.nio.charset.StandardCharsets;
import java.nio.file.Files;
import java.nio.file.Path;
import java.util.List;
import java.util.Map;
import java.util.Set;
import java.util.jar.JarEntry;
import java.util.jar.JarOutputStream;

import static org.junit.jupiter.api.Assertions.*;

class UnitTest {
    @TempDir
    Path tmp;

    @Test
    void versionMatchesTheVersionFile() throws IOException {
        Path file = Path.of("..", "VERSION");
        assertEquals(Files.readString(file).strip(), Core.VERSION, "bump java/VERSION and Core.VERSION together");
    }

    @Test
    void modpackHashMatchesTheServerContractTestVector() {
        assertEquals("a754b323def5d248", Modpack.hash(List.of(new LoadedMod("B", "2"), new LoadedMod("a", "1.0"))));
        // Order and duplicates don't matter
        assertEquals("a754b323def5d248", Modpack.hash(List.of(new LoadedMod("a", "1.0"), new LoadedMod("B", "2"), new LoadedMod("b", "2"))));
    }

    @Test
    void modpackListIsCappedAndTrimmed() {
        List<Map<String, Object>> list = Modpack.list(List.of(new LoadedMod("x".repeat(200), "v".repeat(100))));
        assertEquals(128, ((String) list.get(0).get("id")).length());
        assertEquals(64, ((String) list.get(0).get("version")).length());
    }

    @Test
    void scrubRemovesUserNamesFromPaths() {
        assertEquals("C:\\Users\\<user>\\AppData\\Roaming\\.minecraft\\mods\\a.jar",
                Text.scrub("C:\\Users\\alex\\AppData\\Roaming\\.minecraft\\mods\\a.jar"));
        assertEquals("/Users/<user>/Library/Application Support/minecraft", Text.scrub("/Users/sam.k/Library/Application Support/minecraft"));
        assertEquals("at /home/<user>/.local/share/PrismLauncher", Text.scrub("at /home/jo/.local/share/PrismLauncher"));
        assertEquals("~/x", Text.scrub(System.getProperty("user.home") + "/x"));
        assertEquals("Player <player> fell, Notchs stays", Text.scrub("Player Notch fell, Notchs stays", List.of("Notch")));
        assertEquals("net.minecraft.Notchy kept", Text.scrub("net.minecraft.Notchy kept", List.of("Notch")));
    }

    @Test
    void attributesByPackageMixinHandlerJarAndMixinLines() {
        Attribution a = new Attribution();
        a.index("examplemod", List.of("com.example.mod", "com.example.mod.util"), List.of("examplemod-1.2.0.jar"));
        a.index("othermod", List.of("dev.other"), List.of("othermod.jar"));

        Throwable t = new IllegalStateException("boom");
        t.setStackTrace(new StackTraceElement[] {
                new StackTraceElement("net.minecraft.world.entity.Entity", "tick", "Entity.java", 10),
                new StackTraceElement("com.example.mod.util.Helper", "run", "Helper.java", 20) });
        assertEquals(Set.of("examplemod"), a.owners(t));

        Throwable mixin = new RuntimeException();
        mixin.setStackTrace(new StackTraceElement[] {
                new StackTraceElement("net.minecraft.client.Minecraft", "handler$zza000$othermod$onTick", "Minecraft.java", 1) });
        assertEquals(Set.of("othermod"), a.owners(mixin));

        Throwable wrapped = new RuntimeException("outer", t);
        wrapped.setStackTrace(new StackTraceElement[0]);
        assertEquals(Set.of("examplemod"), a.owners(wrapped));

        Throwable nobody = new RuntimeException();
        nobody.setStackTrace(new StackTraceElement[] { new StackTraceElement("org.unrelated.Thing", "x", null, -1) });
        assertTrue(a.owners(nobody).isEmpty());

        String report = """
                java.lang.NullPointerException: x
                \tat TRANSFORMER/minecraft@26.1/net.minecraft.server.Level.tick(Level.java:5) ~[neoforge-26.1.jar%23200!/:?]
                \tat TRANSFORMER/othermod@1.0/somewhere.Else.go(Else.java:1) ~[othermod.jar%23201!/:?]
                Mixins in Stacktrace:
                \t\tnet.minecraft.world.level.Level:
                \t\t\texamplemod.mixins.json:LevelMixin (from mod examplemod)
                """;
        assertEquals(Set.of("othermod", "examplemod"), a.owners(report));
    }

    @Test
    void indexesPackagesFromARealJarButNotGamePackages() throws IOException {
        Path jar = tmp.resolve("examplemod-1.0.jar");
        try (JarOutputStream out = new JarOutputStream(Files.newOutputStream(jar))) {
            for (String name : List.of("com/example/mod/ExampleMod.class", "com/example/mod/mixin/LevelMixin.class",
                    "net/minecraft/Shaded.class", "META-INF/versions/9/module-info.class", "assets/x.png")) {
                out.putNextEntry(new JarEntry(name));
                out.write(new byte[] { 1 });
                out.closeEntry();
            }
        }
        Attribution a = new Attribution();
        a.index(new LoadedMod("examplemod", "1.0", List.of(jar)));
        Throwable t = new RuntimeException();
        t.setStackTrace(new StackTraceElement[] { new StackTraceElement("com.example.mod.mixin.LevelMixin", "x", null, 1) });
        assertEquals(Set.of("examplemod"), a.owners(t));
        Throwable game = new RuntimeException();
        game.setStackTrace(new StackTraceElement[] { new StackTraceElement("net.minecraft.Shaded", "x", null, 1) });
        assertTrue(a.owners(game).isEmpty());
    }

    @Test
    void parsesAFabricCrashReportWithoutItsSystemDetails() throws IOException {
        String text = resource("crash-reports/crash-fabric.txt");
        CrashReports.Crash crash = CrashReports.parse(Path.of("crash.txt"), 1L, text);
        assertNotNull(crash);
        assertEquals("Ticking entity", crash.description());
        assertEquals("Server thread", crash.thread());
        assertEquals("26.4", crash.gameVersion());
        assertTrue(crash.stack().startsWith("java.lang.NullPointerException: Cannot invoke"), crash.stack());
        assertTrue(crash.stack().contains("handler$zzb000$examplemod$onTick"));
        assertFalse(crash.stack().contains("Fabric Mods"));
        assertFalse(crash.attributionText().contains("sodium"), "system details are never read for attribution");
        assertTrue(crash.attributionText().contains("(from mod examplemod)"));

        Attribution a = new Attribution();
        a.index("examplemod", List.of("com.example.mod"), List.of());
        a.index("sodium", List.of("net.caffeinemc.mods.sodium"), List.of());
        assertEquals(Set.of("examplemod"), a.owners(crash.attributionText()));
    }

    @Test
    void parsesANeoForgeCrashReportAndAttributesByJar() throws IOException {
        CrashReports.Crash crash = CrashReports.parse(Path.of("crash.txt"), 1L, resource("crash-reports/crash-neoforge.txt"));
        assertNotNull(crash);
        assertEquals("Rendering overlay", crash.description());
        Attribution a = new Attribution();
        a.index("examplemod", List.of(), List.of("examplemod-neoforge-2.0.0.jar"));
        assertEquals(Set.of("examplemod"), a.owners(crash.attributionText()));
    }

    @Test
    void findsOnlyNewCrashReports() throws IOException {
        Path dir = Files.createDirectories(tmp.resolve("crash-reports"));
        Path old = dir.resolve("crash-2026-12-01_10.00.00-server.txt");
        Files.writeString(old, resource("crash-reports/crash-fabric.txt"));
        Files.setLastModifiedTime(old, java.nio.file.attribute.FileTime.fromMillis(1_000));
        Path fresh = dir.resolve("crash-2026-12-18_10.00.00-client.txt");
        Files.writeString(fresh, resource("crash-reports/crash-neoforge.txt"));
        Files.setLastModifiedTime(fresh, java.nio.file.attribute.FileTime.fromMillis(5_000));
        Files.writeString(dir.resolve("notes.txt"), "not a report");
        List<CrashReports.Crash> found = CrashReports.newSince(dir, 2_000, 5);
        assertEquals(1, found.size());
        assertEquals("Rendering overlay", found.get(0).description());
    }

    @Test
    void settingsRoundTripKeepsThePlayersValuesAndListsMods() throws IOException {
        Settings s = Settings.load(tmp, Settings.Mode.NOTICE);
        assertNull(s.crashReports);
        assertEquals(Settings.Mode.NOTICE, s.mode);
        s.usageStats = false;
        s.mods.put("noisymod", false);
        s.save(List.of("examplemod", "noisymod"), "Minecraft");
        String text = Files.readString(tmp.resolve(Settings.FILE));
        assertTrue(text.contains("#   examplemod"));
        assertTrue(text.contains("usage_stats = false"));
        assertTrue(text.contains("# crash_reports = true"), "unset values stay commented out");

        Files.writeString(tmp.resolve(Settings.FILE), text.replace("consent = \"notice\"", "consent = \"ask\" # my choice"));
        Settings again = Settings.load(tmp, Settings.Mode.NOTICE);
        assertEquals(Settings.Mode.ASK, again.mode);
        assertEquals(Boolean.FALSE, again.usageStats);
        assertNull(again.crashReports);
        assertFalse(again.modAllowed("noisymod"));
        assertTrue(again.modAllowed("examplemod"));
    }

    @Test
    void queueIsBoundedAndSurvivesTornLines() throws IOException {
        EventStore q = new EventStore(tmp, "my:mod");
        for (int i = 0; i < EventStore.MAX_EVENTS + 20; i += 10) {
            List<String> lines = new java.util.ArrayList<>();
            for (int j = 0; j < 10; j++) lines.add("{\"n\":" + (i + j) + "}");
            q.append(lines);
        }
        List<String> all = q.read();
        assertEquals(EventStore.MAX_EVENTS, all.size());
        assertEquals("{\"n\":20}", all.get(0));
        Files.writeString(tmp.resolve("my_mod.jsonl"), "{\"a\":1}\n{\"b\":", StandardCharsets.UTF_8);
        assertEquals(List.of("{\"a\":1}"), q.read());
        q.drop(1);
        assertEquals(0, q.size());
    }

    @Test
    void stackFormatKeepsCausesAndCapsFrames() {
        Throwable cause = new IllegalArgumentException("inner");
        Throwable t = new RuntimeException("outer", cause);
        StackTraceElement[] many = new StackTraceElement[100];
        for (int i = 0; i < many.length; i++) many[i] = new StackTraceElement("a.B", "m" + i, "B.java", i);
        t.setStackTrace(many);
        String s = Stacks.format(t);
        assertTrue(s.startsWith("java.lang.RuntimeException: outer\n    at a.B.m0(B.java:0)"));
        assertTrue(s.contains("... 60 more"));
        assertTrue(s.contains("Caused by: java.lang.IllegalArgumentException: inner"));
    }

    @Test
    void jsonEscapesAndWritesNumbers() {
        assertEquals("{\"a\":\"x\\\"y\\n\",\"b\":1,\"c\":1.5,\"d\":[true,null]}",
                Json.write(json()));
    }

    private static Map<String, Object> json() {
        Map<String, Object> m = new java.util.LinkedHashMap<>();
        m.put("a", "x\"y\n");
        m.put("b", 1.0);
        m.put("c", 1.5);
        m.put("d", java.util.Arrays.asList(true, null));
        return m;
    }

    @Test
    void retryAfterComesFromTheHeaderOrBody() {
        assertEquals(120, Sender.retryAfter("120", ""));
        assertEquals(30, Sender.retryAfter(null, "{\"rate_limited\": true, \"retry_after\": 30, \"dropped\": 4}"));
        assertEquals(0, Sender.retryAfter(null, "{}"));
    }

    private String resource(String name) throws IOException {
        try (InputStream in = getClass().getClassLoader().getResourceAsStream(name)) {
            assertNotNull(in, name);
            return new String(in.readAllBytes(), StandardCharsets.UTF_8);
        }
    }
}
