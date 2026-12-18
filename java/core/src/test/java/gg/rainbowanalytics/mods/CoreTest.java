package gg.rainbowanalytics.mods;

import com.sun.net.httpserver.HttpServer;
import gg.rainbowanalytics.mods.internal.Core;
import gg.rainbowanalytics.mods.internal.Sender;
import gg.rainbowanalytics.mods.internal.Settings;
import org.junit.jupiter.api.AfterEach;
import org.junit.jupiter.api.BeforeEach;
import org.junit.jupiter.api.Test;
import org.junit.jupiter.api.io.TempDir;

import java.io.ByteArrayInputStream;
import java.io.IOException;
import java.io.InputStream;
import java.net.InetSocketAddress;
import java.nio.charset.StandardCharsets;
import java.nio.file.Files;
import java.nio.file.Path;
import java.util.ArrayList;
import java.util.Collection;
import java.util.List;
import java.util.Map;
import java.util.Optional;
import java.util.concurrent.CopyOnWriteArrayList;
import java.util.function.BooleanSupplier;
import java.util.zip.GZIPInputStream;

import static org.junit.jupiter.api.Assertions.*;

/** The whole core against a fake collector: consent modes, attribution, queueing, rate limits. */
class CoreTest {
    static final String KEY = "rbm_0123456789abcdef0123456789abcdef";
    static final String OTHER_KEY = "rbm_ffffffffffffffffffffffffffffffff";

    @TempDir
    Path tmp;

    HttpServer server;
    final List<String> bodies = new CopyOnWriteArrayList<>();
    final List<String> paths = new CopyOnWriteArrayList<>();
    final List<Boolean> signaturesOk = new CopyOnWriteArrayList<>();
    volatile String nextResponse = "{}";
    volatile String nextRetryAfter;
    volatile int status = 200;

    FakePlatform platform;

    @BeforeEach
    void setUp() throws IOException {
        RainbowMod.resetForTests();
        server = HttpServer.create(new InetSocketAddress("127.0.0.1", 0), 0);
        server.createContext("/", exchange -> {
            byte[] raw = exchange.getRequestBody().readAllBytes();
            String key = exchange.getRequestURI().getPath().split("/")[2];
            signaturesOk.add(Sender.sign(raw, key).equals(exchange.getRequestHeaders().getFirst("Authorization")));
            InputStream in = new ByteArrayInputStream(raw);
            if ("gzip".equals(exchange.getRequestHeaders().getFirst("Content-Encoding"))) in = new GZIPInputStream(in);
            bodies.add(new String(in.readAllBytes(), StandardCharsets.UTF_8));
            paths.add(exchange.getRequestURI().getPath());
            byte[] out = nextResponse.getBytes(StandardCharsets.UTF_8);
            if (nextRetryAfter != null) exchange.getResponseHeaders().add("Retry-After", nextRetryAfter);
            exchange.sendResponseHeaders(status, out.length);
            exchange.getResponseBody().write(out);
            exchange.close();
        });
        server.start();
        System.setProperty("rainbow.host", "http://127.0.0.1:" + server.getAddress().getPort());
        platform = new FakePlatform(tmp);
    }

    @AfterEach
    void tearDown() {
        RainbowMod.resetForTests();
        server.stop(0);
        System.clearProperty("rainbow.host");
    }

    String all() {
        return String.join("\n", bodies);
    }

    static void await(BooleanSupplier condition, String what) throws InterruptedException {
        for (int i = 0; i < 300; i++) {
            if (condition.getAsBoolean()) return;
            Thread.sleep(20);
        }
        fail("timed out waiting for " + what);
    }

    @Test
    void noticeModeSendsSessionsEventsAndErrorsWithContext() throws Exception {
        // Registering before the loader adapter starts the core is fine: events wait
        RainbowMod mod = RainbowMod.register("examplemod", KEY);
        mod.event("config:hard_mode", 1).track("structure_found", Map.of("type", "ancient_city", "depth", -52));
        mod.dimension(1, "hardcore").breadcrumb("Loaded 12 recipes");
        mod.error(new IllegalStateException("bad recipe"));
        Core core = Core.start(platform, Settings.Mode.NOTICE);
        core.flushToDiskForTests();
        core.shutdown();

        String sent = all();
        assertTrue(paths.stream().allMatch(p -> p.equals("/v2/" + KEY + "/events")), paths.toString());
        assertTrue(signaturesOk.stream().allMatch(b -> b), "HMAC under the mod key");
        assertTrue(sent.contains("\"category\":\"user\""));
        assertTrue(sent.contains("\"mods\":[{\"id\":\"examplemod\",\"version\":\"1.2.0\"},{\"id\":\"sodium\",\"version\":\"0.8.0\"}]"), sent);
        assertTrue(sent.contains("\"event_id\":\"config:hard_mode\",\"value\":1"), sent);
        assertTrue(sent.contains("\"custom_fields\":{"));
        assertTrue(sent.contains("\"category\":\"session_end\""));
        assertTrue(sent.contains("\"sdk_version\":\"rainbow-fabric 0.1.0\""));
        assertTrue(sent.contains("\"host_game\":\"minecraft\",\"host_game_version\":\"26.4\",\"loader\":\"fabric\",\"loader_version\":\"0.20.1\""), sent);
        assertTrue(sent.contains("\"build\":\"1.2.0\""));
        assertTrue(sent.contains("\"custom_01\":\"hardcore\""));
        assertTrue(sent.contains("bad recipe") && sent.contains("\"message\":\"Loaded 12 recipes\""), "error with breadcrumbs");
        assertFalse(sent.contains("\"environment\""));
        assertTrue(Files.readString(tmp.resolve("config").resolve(Settings.FILE)).contains("#   examplemod"));

        // The one-time notice, then nothing until a new mod registers
        RainbowMod.resetForTests();
        RainbowMod.register("examplemod", KEY);
        Core again = Core.start(platform, Settings.Mode.NOTICE);
        again.flushToDiskForTests();
        Optional<Prompt> notice = again.nextPrompt();
        assertTrue(notice.isPresent());
        assertTrue(notice.get().message().contains("examplemod"));
        assertEquals("Got it", notice.get().yes());
        notice.get().answer().accept(true);
        assertTrue(again.nextPrompt().isEmpty());
    }

    @Test
    void uncaughtExceptionsGoOnlyToRegisteredModsInTheStack() throws Exception {
        RainbowMod.register("examplemod", KEY);
        RainbowMod.register("othermod", OTHER_KEY);
        platform.mods.add(new LoadedMod("othermod", "3.0"));
        Core core = Core.start(platform, Settings.Mode.NOTICE);
        core.flushToDiskForTests();
        core.attribution().index("examplemod", List.of("com.example.mod"), List.of());
        core.attribution().index("othermod", List.of("dev.other"), List.of());

        Throwable mine = new NullPointerException("from my mod");
        mine.setStackTrace(new StackTraceElement[] { new StackTraceElement("com.example.mod.Thing", "tick", "Thing.java", 3) });
        Thread t = new Thread(() -> { throw new RuntimeException("wrapped", mine); }, "Worker-1");
        Thread.UncaughtExceptionHandler handler = Thread.getDefaultUncaughtExceptionHandler();
        handler.uncaughtException(t, new RuntimeException("wrapped", mine));

        Throwable nobody = new RuntimeException("not ours");
        nobody.setStackTrace(new StackTraceElement[] { new StackTraceElement("org.unrelated.X", "y", null, 1) });
        handler.uncaughtException(t, nobody);
        core.flushToDiskForTests();
        core.shutdown();

        String mineBodies = String.join("\n", bodiesFor(KEY));
        String otherBodies = String.join("\n", bodiesFor(OTHER_KEY));
        assertTrue(mineBodies.contains("from my mod"));
        assertTrue(mineBodies.contains("\"thread\":\"Worker-1\""));
        assertFalse(otherBodies.contains("from my mod"));
        assertFalse(all().contains("not ours"), "errors that touch no registered mod stay on the machine");
    }

    @Test
    void crashReportsFromTheLastRunAreAttributedAndSentOnce() throws Exception {
        Path dir = Files.createDirectories(tmp.resolve("crash-reports"));
        try (InputStream in = getClass().getClassLoader().getResourceAsStream("crash-reports/crash-fabric.txt")) {
            Files.write(dir.resolve("crash-2026-12-18_10.00.00-server.txt"), in.readAllBytes());
        }
        platform.crashDir = dir;
        platform.mods.get(0).codeRoots();
        RainbowMod.register("examplemod", KEY);
        Core core = Core.start(platform, Settings.Mode.NOTICE);
        core.flushToDiskForTests();
        core.shutdown();
        String sent = all();
        assertTrue(sent.contains("\"error_source\":\"crash_report\""), sent);
        assertTrue(sent.contains("\"crash_description\":\"Ticking entity\""));
        assertFalse(sent.contains("Rex"), "entity names in the report's details are never sent");

        bodies.clear();
        RainbowMod.resetForTests();
        RainbowMod.register("examplemod", KEY);
        Core again = Core.start(platform, Settings.Mode.NOTICE);
        again.flushToDiskForTests();
        again.shutdown();
        assertFalse(all().contains("crash_report"), "a report is only sent once");
    }

    @Test
    void askModeHoldsCrashReportsUntilThePlayerSaysYes() throws Exception {
        RainbowMod mod = RainbowMod.register("examplemod", KEY);
        Core core = Core.start(platform, Settings.Mode.ASK);
        core.flushToDiskForTests();
        mod.event("config:hard_mode").error("held back");
        core.flushToDiskForTests();
        Thread.sleep(200);
        assertTrue(bodies.isEmpty(), "nothing is sent before an answer: " + all());
        assertFalse(mod.usageStatsOn());

        Prompt ask = core.nextPrompt().orElseThrow();
        assertTrue(ask.title().contains("crash reports"));
        assertTrue(ask.message().contains("Nothing is sent unless you say yes"));
        ask.answer().accept(true);
        Prompt usage = core.nextPrompt().orElseThrow();
        assertTrue(usage.title().contains("usage"));
        usage.answer().accept(false);
        assertTrue(core.nextPrompt().isEmpty());
        core.flushToDiskForTests();
        core.shutdown();
        String sent = all();
        assertTrue(sent.contains("held back"), sent);
        assertFalse(sent.contains("config:hard_mode"), "usage from before the answer is never kept");
        String file = Files.readString(tmp.resolve("config").resolve(Settings.FILE));
        assertTrue(file.contains("crash_reports = true") && file.contains("usage_stats = false"), file);
    }

    @Test
    void turnedOffMeansNothingIsSent() throws Exception {
        Files.createDirectories(tmp.resolve("config"));
        Files.writeString(tmp.resolve("config").resolve(Settings.FILE), "crash_reports = false\nusage_stats = false\n");
        RainbowMod mod = RainbowMod.register("examplemod", KEY);
        Core core = Core.start(platform, Settings.Mode.NOTICE);
        core.flushToDiskForTests();
        mod.event("x").error("y");
        core.flushToDiskForTests();
        core.shutdown();
        assertTrue(bodies.isEmpty(), all());
        assertTrue(Files.readString(tmp.resolve("config").resolve(Settings.FILE)).contains("crash_reports = false"));
    }

    @Test
    void perModSwitchTurnsOneModOff() throws Exception {
        Files.createDirectories(tmp.resolve("config"));
        Files.writeString(tmp.resolve("config").resolve(Settings.FILE), "[mods]\nexamplemod = false\n");
        RainbowMod.register("examplemod", KEY).error("nope");
        Core core = Core.start(platform, Settings.Mode.NOTICE);
        core.flushToDiskForTests();
        core.shutdown();
        assertTrue(bodies.isEmpty(), all());
    }

    @Test
    void devRunsGoToDevelopmentData() throws Exception {
        platform.dev = true;
        RainbowMod.register("examplemod", KEY).event("x");
        Core core = Core.start(platform, Settings.Mode.NOTICE);
        core.flushToDiskForTests();
        core.shutdown();
        assertTrue(all().contains("\"environment\":\"development\""));
    }

    @Test
    void rateLimitedBatchesAreNotResentAndSendingPauses() throws Exception {
        nextResponse = "{\"rate_limited\": true, \"retry_after\": 3600, \"dropped\": 1}";
        nextRetryAfter = "3600";
        RainbowMod mod = RainbowMod.register("examplemod", KEY);
        Core core = Core.start(platform, Settings.Mode.NOTICE);
        core.flushToDiskForTests();
        await(() -> bodies.size() >= 1, "first batch");
        mod.error("after the limit");
        core.flushToDiskForTests();
        Thread.sleep(300);
        assertEquals(1, bodies.size(), "paused until Retry-After");
        assertFalse(all().contains("after the limit"));
        core.shutdown();
        assertEquals(1, bodies.size(), "still paused at exit; the error stays queued on disk");
        assertTrue(Files.readString(tmp.resolve("data/queue/examplemod.jsonl")).contains("after the limit"));
    }

    @Test
    void aRefusedKeyStopsSendingForThatModOnly() throws Exception {
        status = 401;
        RainbowMod.register("examplemod", KEY).error("x");
        Core core = Core.start(platform, Settings.Mode.NOTICE);
        core.flushToDiskForTests();
        await(() -> platform.warnings.stream().anyMatch(w -> w.contains("refused")), "a warning");
        core.shutdown();
    }

    @Test
    void badCallsNeverThrow() {
        RainbowMod none = RainbowMod.register("examplemod", "not a key");
        none.event("a").error((Throwable) null).track("Bad Name", null).progression(null);
        RainbowMod.of("never-registered").event("x");
        RainbowMod ok = RainbowMod.register("examplemod", KEY);
        ok.event("a:b:c:d:e:f").track("Bad Name", Map.of()).progression(RainbowMod.Progression.START).dimension(9, "x");
        assertSame(ok, RainbowMod.of("examplemod"));
        assertSame(ok, RainbowMod.register("examplemod", KEY));
    }

    public static final class FakeHytalePlugin {
        public Object getIdentifier() { return "com.example:Waystones"; }
    }

    @Test
    void registerTakesAPluginObject() {
        RainbowMod mod = RainbowMod.register(new FakeHytalePlugin(), KEY);
        assertEquals("com.example:Waystones", mod.id());
        assertSame(mod, RainbowMod.of(new FakeHytalePlugin()));
        assertEquals("", RainbowMod.register(new Object(), KEY).id());
    }

    List<String> bodiesFor(String key) {
        List<String> out = new ArrayList<>();
        for (int i = 0; i < paths.size(); i++) if (paths.get(i).contains(key)) out.add(bodies.get(i));
        return out;
    }

    static final class FakePlatform implements Platform {
        final Path root;
        final List<LoadedMod> mods = new ArrayList<>(List.of(new LoadedMod("examplemod", "1.2.0"), new LoadedMod("sodium", "0.8.0")));
        final List<String> warnings = new CopyOnWriteArrayList<>();
        volatile boolean dev;
        volatile Path crashDir;

        FakePlatform(Path root) {
            this.root = root;
        }

        @Override public String hostGame() { return "minecraft"; }
        @Override public String hostGameVersion() { return "26.4"; }
        @Override public String loader() { return "fabric"; }
        @Override public String loaderVersion() { return "0.20.1"; }
        @Override public String sdkKey() { return "fabric"; }
        @Override public List<LoadedMod> loadedMods() { return mods; }
        @Override public Path configDir() { return root.resolve("config"); }
        @Override public Path dataDir() { return root.resolve("data"); }
        @Override public boolean development() { return dev; }
        @Override public String side() { return "client"; }
        @Override public Path crashReportDir() { return crashDir; }
        @Override public Collection<String> privateWords() { return List.of("Steve"); }
        @Override public void log(boolean warning, String message) { if (warning) warnings.add(message); }
    }
}
