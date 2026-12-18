package gg.rainbowanalytics.mods.internal;

import gg.rainbowanalytics.mods.LoadedMod;
import gg.rainbowanalytics.mods.Platform;
import gg.rainbowanalytics.mods.Prompt;
import gg.rainbowanalytics.mods.minecraft.CrashReports;

import java.nio.file.Path;
import java.util.ArrayList;
import java.util.Collection;
import java.util.HashMap;
import java.util.LinkedHashMap;
import java.util.LinkedHashSet;
import java.util.List;
import java.util.Locale;
import java.util.Map;
import java.util.Optional;
import java.util.Set;
import java.util.TreeSet;
import java.util.UUID;
import java.util.concurrent.ConcurrentHashMap;
import java.util.concurrent.ConcurrentLinkedQueue;
import java.util.concurrent.atomic.AtomicInteger;

/**
 * The one runtime every Rainbow mod in a game install shares: one consent state, one install id,
 * one disk queue per mod and one background thread that sends. Mods talk to it through
 * {@link gg.rainbowanalytics.mods.RainbowMod}; the loader adapter starts it with {@link #start}.
 *
 * <p>Calls from mods only build a small draft and put it on a queue, so nothing here runs on the
 * game thread: the sender thread adds the context, checks consent, writes to disk and posts.
 */
public final class Core {
    public static final String VERSION = "0.1.0";
    public static final String DEFAULT_HOST = "https://rainbowanalytics.gg";
    static final int MAX_DRAFTS = 2_000;
    static final int BATCH = 100;
    static final int MAX_SAME_ERROR_PER_SESSION = 5;
    static final int MAX_SAME_EVENT_PER_MINUTE = 60;
    static final long FLUSH_INTERVAL_MS = 20_000;

    /** What a mod asked to send, before the sender thread adds context. */
    public record Draft(String modId, String category, Map<String, Object> fields, boolean attribute, Throwable error, String errorText) {}

    /** A registered mod: its key and its own breadcrumbs and dimensions. */
    public static final class Registration {
        public final String modId;
        public final String key;
        public final Breadcrumbs breadcrumbs = new Breadcrumbs();
        public final String[] dimensions = new String[3];
        volatile boolean started;
        volatile boolean badKey;
        volatile long pausedUntil;
        long backoffMs = 0;
        EventStore queue;
        EventStore pending;
        long sessionNum;
        final Map<String, Integer> errorCounts = new HashMap<>();
        final Map<String, int[]> eventCounts = new HashMap<>();
        long eventMinute;

        Registration(String modId, String key) {
            this.modId = modId;
            this.key = key;
        }
    }

    private static volatile Core instance;
    private static final Map<String, Registration> REGISTRATIONS = new ConcurrentHashMap<>();
    private static final ConcurrentLinkedQueue<Draft> DRAFTS = new ConcurrentLinkedQueue<>();
    private static final AtomicInteger DRAFT_COUNT = new AtomicInteger();

    private final Platform platform;
    private final Sender sender;
    private final Settings.Mode defaultMode;
    private final Attribution attribution = new Attribution();
    private final Object wake = new Object();
    private final long startedAt = System.currentTimeMillis();
    private final String sessionId = UUID.randomUUID().toString();
    private volatile boolean running = true;
    private volatile boolean shutDown;
    private Settings settings;
    private State state;
    private String installId;
    private List<LoadedMod> mods = List.of();
    private String modpackHash = "";
    private Thread worker;
    private Thread shutdownHook;
    private Thread.UncaughtExceptionHandler previousHandler;
    private final Map<String, Object> context = new LinkedHashMap<>();
    private volatile boolean ready;

    private Core(Platform platform, String host, Settings.Mode defaultMode) {
        this.platform = platform;
        this.sender = new Sender(host);
        this.defaultMode = defaultMode;
    }

    // ── Start and stop (called by the loader adapter) ─────────────────────────

    /** Starts the shared runtime once per game launch. Later calls return the running one. */
    public static synchronized Core start(Platform platform, Settings.Mode defaultMode) {
        if (instance != null && !instance.shutDown) return instance;
        String host = System.getProperty("rainbow.host", System.getenv().getOrDefault("RAINBOW_HOST", DEFAULT_HOST));
        Core core = new Core(platform, host, defaultMode);
        instance = core;
        core.worker = new Thread(core::run, "Rainbow Analytics sender");
        core.worker.setDaemon(true);
        core.worker.setPriority(Thread.MIN_PRIORITY);
        core.worker.start();
        core.shutdownHook = new Thread(core::shutdown, "Rainbow Analytics shutdown");
        try {
            Runtime.getRuntime().addShutdownHook(core.shutdownHook);
        } catch (IllegalStateException | SecurityException ignored) {
            // Already shutting down
        }
        core.installUncaughtHandler();
        return core;
    }

    public static Core instance() {
        return instance;
    }

    /**
     * Sends session ends, saves what's queued and makes one short attempt to deliver it. Runs from the
     * JVM shutdown hook, or from the adapter when a server stops or a plugin is unloaded.
     */
    public void shutdown() {
        synchronized (this) {
            if (shutDown) return;
            shutDown = true;
        }
        try {
            if (Thread.getDefaultUncaughtExceptionHandler() instanceof RainbowHandler) {
                Thread.setDefaultUncaughtExceptionHandler(previousHandler);
            }
            if (Thread.currentThread() != shutdownHook) {
                try {
                    Runtime.getRuntime().removeShutdownHook(shutdownHook);
                } catch (IllegalStateException | SecurityException ignored) {
                    // The JVM is already exiting
                }
            }
            running = false;
            synchronized (wake) {
                wake.notifyAll();
            }
            if (worker != null) worker.join(2_000);
            if (!ready) return;
            long length = Math.max(0, (System.currentTimeMillis() - startedAt) / 1000);
            for (Registration r : REGISTRATIONS.values()) {
                if (!r.started) continue;
                Map<String, Object> f = new LinkedHashMap<>();
                f.put("length", length);
                enqueue(new Draft(r.modId, "session_end", f, false, null, null));
            }
            scanCrashReports();
            drain();
            // One quick try, so a crash report from this run arrives without waiting for the next launch
            long deadline = System.currentTimeMillis() + 1_500;
            for (Registration r : REGISTRATIONS.values()) {
                if (System.currentTimeMillis() > deadline) break;
                sendSome(r, 1);
            }
            state.save();
        } catch (Throwable ignored) {
            // Never get in the way of the game closing
        } finally {
            if (instance == this) instance = null;
        }
    }

    // ── From mods ─────────────────────────────────────────────────────────────

    public static Registration register(String modId, String key) {
        Registration fresh = new Registration(modId, key);
        Registration existing = REGISTRATIONS.putIfAbsent(modId, fresh);
        Registration r = existing != null ? existing : fresh;
        Core core = instance;
        if (core != null) core.signal();
        return r;
    }

    public static Registration registration(String modId) {
        return REGISTRATIONS.get(modId);
    }

    public static void enqueue(Draft draft) {
        if (DRAFT_COUNT.get() >= MAX_DRAFTS) return;
        DRAFTS.add(draft);
        DRAFT_COUNT.incrementAndGet();
        Core core = instance;
        if (core != null && draft.category().equals("error")) core.signal();
    }

    /** Whether events of this kind would be sent (or held for an answer) for this mod right now. */
    public static boolean allowed(String modId, boolean error) {
        Core core = instance;
        if (core == null || !core.ready) return true;
        Settings s = core.settings;
        if (!s.modAllowed(modId)) return false;
        Boolean b = error ? s.crashReports : s.usageStats;
        if (b != null) return b;
        return s.mode == Settings.Mode.NOTICE || error;
    }

    private void signal() {
        synchronized (wake) {
            wake.notifyAll();
        }
    }

    // ── Prompts and settings (for adapters) ───────────────────────────────────

    /** The next notice or question for the player, if any. Client adapters show it on the title screen. */
    public Optional<Prompt> nextPrompt() {
        if (!ready) return Optional.empty();
        List<String> names = registeredNames();
        if (names.isEmpty()) return Optional.empty();
        String list = String.join(", ", names);
        String what = "Sent: errors that involve " + (names.size() == 1 ? "that mod" : "those mods")
                + ", which features are used, game and mod versions, your mod list and OS, and a random install id. "
                + "Never your username, account, worlds or chat.";
        if (settings.mode == Settings.Mode.ASK) {
            if (settings.crashReports == null) {
                int waiting = 0;
                for (Registration r : REGISTRATIONS.values()) if (r.pending != null) waiting += r.pending.size();
                String lead = waiting > 0
                        ? "The game crashed, and " + list + " can send the crash report to " + (names.size() == 1 ? "its author" : "their authors") + "."
                        : list + (names.size() == 1 ? " uses" : " use") + " Rainbow Analytics to send crash reports to " + (names.size() == 1 ? "its author" : "their authors") + ".";
                return Optional.of(new Prompt("Send crash reports to mod authors?",
                        lead + " Nothing is sent unless you say yes. " + what + " Change this any time in config/" + Settings.FILE + ".",
                        "Send crash reports", "Don't send", yes -> answerCrash(yes)));
            }
            if (settings.usageStats == null && !Boolean.FALSE.equals(settings.crashReports)) {
                return Optional.of(new Prompt("Also send usage stats?",
                        "Usage stats tell " + list + (names.size() == 1 ? "'s author" : "'s authors")
                                + " which features and settings people use. Change this any time in config/" + Settings.FILE + ".",
                        "Send usage stats", "No thanks", yes -> answerUsage(yes)));
            }
            return Optional.empty();
        }
        if (Boolean.FALSE.equals(settings.crashReports) && Boolean.FALSE.equals(settings.usageStats)) return Optional.empty();
        Set<String> seen = new TreeSet<>(List.of(state.get("notice_mods", "").split(",")));
        boolean unseen = false;
        for (Registration r : REGISTRATIONS.values()) if (r.started && !seen.contains(r.modId)) unseen = true;
        if (!unseen) return Optional.empty();
        return Optional.of(new Prompt("Crash reports for your mods",
                list + (names.size() == 1 ? " uses" : " use") + " Rainbow Analytics to send crash reports and usage stats to "
                        + (names.size() == 1 ? "its author" : "their authors") + ", so they can fix crashes faster. " + what
                        + " Turn either off any time in config/" + Settings.FILE + ".",
                "Got it", "Turn off", ok -> answerNotice(ok)));
    }

    private void answerNotice(boolean ok) {
        Set<String> seen = new TreeSet<>(List.of(state.get("notice_mods", "").split(",")));
        seen.remove("");
        for (Registration r : REGISTRATIONS.values()) if (r.started) seen.add(r.modId);
        state.set("notice_mods", String.join(",", seen));
        state.save();
        if (!ok) {
            settings.crashReports = false;
            settings.usageStats = false;
            for (Registration r : REGISTRATIONS.values()) if (r.queue != null) r.queue.clear();
        }
        saveSettings();
    }

    private void answerCrash(boolean yes) {
        settings.crashReports = yes;
        if (!yes) settings.usageStats = false;
        saveSettings();
        signal();
    }

    private void answerUsage(boolean yes) {
        settings.usageStats = yes;
        saveSettings();
    }

    private List<String> registeredNames() {
        List<String> out = new ArrayList<>();
        for (Registration r : REGISTRATIONS.values()) if (r.started) out.add(r.modId);
        out.sort(String.CASE_INSENSITIVE_ORDER);
        return out;
    }

    private synchronized void saveSettings() {
        settings.save(registeredNames(), platform.hostGame().substring(0, 1).toUpperCase(Locale.ROOT) + platform.hostGame().substring(1));
    }

    public Settings settings() {
        return settings;
    }

    public Platform platform() {
        return platform;
    }

    public Attribution attribution() {
        return attribution;
    }

    public boolean ready() {
        return ready;
    }

    // ── The sender thread ─────────────────────────────────────────────────────

    private void run() {
        try {
            boot();
        } catch (Throwable t) {
            platform.log(true, "Rainbow Analytics couldn't start, so nothing will be sent this session: " + t);
            return;
        }
        while (running) {
            try {
                startNewRegistrations();
                drain();
                for (Registration r : REGISTRATIONS.values()) sendSome(r, 5);
                synchronized (wake) {
                    if (running && DRAFTS.isEmpty()) wake.wait(FLUSH_INTERVAL_MS);
                }
            } catch (InterruptedException e) {
                return;
            } catch (Throwable t) {
                // Keep going: one bad event must not stop the rest
                try {
                    Thread.sleep(5_000);
                } catch (InterruptedException e) {
                    return;
                }
            }
        }
    }

    private void boot() {
        Path data = platform.dataDir();
        state = new State(data);
        installId = state.installId();
        settings = Settings.load(platform.configDir(), defaultMode);
        mods = platform.loadedMods();
        modpackHash = Modpack.hash(mods);
        context.put("host_game", platform.hostGame());
        context.put("host_game_version", Text.cap(platform.hostGameVersion(), 64));
        context.put("loader", Text.cap(platform.loader(), 64));
        context.put("loader_version", Text.cap(platform.loaderVersion(), 64));
        context.put("modpack_hash", modpackHash);
        context.put("side", platform.side());
        ready = true;
        startNewRegistrations();
        // First launch with this library: look back a day for crash reports, never further
        if (state.getLong("crash_scan_since", 0) == 0) state.set("crash_scan_since", Long.toString(startedAt - 86_400_000L));
        scanCrashReports();
        state.save();
    }

    private void startNewRegistrations() {
        if (!ready) return;
        boolean any = false;
        for (Registration r : REGISTRATIONS.values()) {
            if (r.started) continue;
            r.started = true;
            any = true;
            Optional<LoadedMod> mod = platform.mod(r.modId);
            if (mod.isEmpty()) {
                platform.log(true, "Rainbow Analytics: \"" + r.modId + "\" registered but no loaded mod has that id. Use your mod id.");
            }
            mod.ifPresent(attribution::index);
            r.queue = new EventStore(platform.dataDir().resolve("queue"), r.modId);
            r.pending = new EventStore(platform.dataDir().resolve("pending"), r.modId);
            r.sessionNum = state.increment("session_num." + r.modId);
            Map<String, Object> start = new LinkedHashMap<>();
            start.put("mods", Modpack.list(mods));
            enqueue(new Draft(r.modId, "user", start, false, null, null));
        }
        if (any) {
            state.save();
            saveSettings();
            if (!platform.interactive()) logServerNotice();
        }
    }

    private void logServerNotice() {
        List<String> names = registeredNames();
        if (names.isEmpty()) return;
        String file = platform.configDir().resolve(Settings.FILE).toString();
        if (settings.mode == Settings.Mode.ASK && settings.crashReports == null) {
            platform.log(false, "Rainbow Analytics: " + String.join(", ", names) + " can send crash reports to their authors. "
                    + "Nothing is sent until you set crash_reports = true in " + file + ".");
        } else if (!Boolean.FALSE.equals(settings.crashReports) || !Boolean.FALSE.equals(settings.usageStats)) {
            platform.log(false, "Rainbow Analytics: sending crash reports and usage stats for " + String.join(", ", names)
                    + " to their authors (no player names, accounts, worlds or chat). Turn off in " + file + ".");
        }
    }

    /** Turns drafts into finished events on disk (or drops them, per the player's switches). */
    private void drain() {
        if (!ready) return;
        Map<Registration, List<String>> toQueue = new LinkedHashMap<>();
        Map<Registration, List<String>> toPend = new LinkedHashMap<>();
        Draft d;
        while ((d = DRAFTS.poll()) != null) {
            DRAFT_COUNT.decrementAndGet();
            for (Map.Entry<Registration, Map<String, Object>> e : finish(d).entrySet()) {
                Registration r = e.getKey();
                boolean error = d.category().equals("error");
                boolean session = d.category().equals("user") || d.category().equals("session_end");
                String line = Json.write(e.getValue());
                if (!settings.modAllowed(r.modId)) continue;
                Boolean sw = error ? settings.crashReports : settings.usageStats;
                if (session) {
                    // Sessions are what crash rates are measured against: sent when either switch is on
                    if (Boolean.FALSE.equals(settings.crashReports) && Boolean.FALSE.equals(settings.usageStats)) continue;
                    if (settings.mode == Settings.Mode.ASK && settings.crashReports == null && settings.usageStats == null) continue;
                } else if (sw == null && settings.mode == Settings.Mode.ASK) {
                    if (error) toPend.computeIfAbsent(r, k -> new ArrayList<>()).add(line);
                    continue;
                } else if (Boolean.FALSE.equals(sw)) {
                    continue;
                }
                toQueue.computeIfAbsent(r, k -> new ArrayList<>()).add(line);
            }
        }
        toQueue.forEach((r, lines) -> r.queue.append(lines));
        toPend.forEach((r, lines) -> r.pending.append(lines));
        // A yes in ask mode releases what was held; a no throws it away
        for (Registration r : REGISTRATIONS.values()) {
            if (r.pending == null) continue;
            if (Boolean.TRUE.equals(settings.crashReports)) {
                List<String> held = r.pending.read();
                if (!held.isEmpty()) {
                    r.queue.append(held);
                    r.pending.clear();
                }
            } else if (Boolean.FALSE.equals(settings.crashReports)) {
                r.pending.clear();
            }
        }
    }

    /** The finished event for each mod it goes to (an attributed error can go to several). */
    private Map<Registration, Map<String, Object>> finish(Draft d) {
        Map<Registration, Map<String, Object>> out = new LinkedHashMap<>();
        Collection<String> targets;
        if (d.attribute()) {
            targets = d.error() != null ? attribution.owners(d.error()) : attribution.owners(d.errorText() == null ? "" : d.errorText());
        } else {
            targets = List.of(d.modId());
        }
        for (String modId : targets) {
            Registration r = REGISTRATIONS.get(modId);
            if (r == null || !r.started || r.badKey) continue;
            if (!underRepeatLimit(r, d)) continue;
            out.put(r, event(r, d));
        }
        return out;
    }

    private boolean underRepeatLimit(Registration r, Draft d) {
        if (d.category().equals("error")) {
            String message = String.valueOf(d.fields().getOrDefault("message", ""));
            String[] lines = message.split("\n", 5);
            String sig = String.join("\n", java.util.Arrays.copyOf(lines, Math.min(lines.length, 4)));
            int n = r.errorCounts.merge(sig, 1, Integer::sum);
            return n <= MAX_SAME_ERROR_PER_SESSION;
        }
        if (d.category().equals("user") || d.category().equals("session_end")) return true;
        long minute = System.currentTimeMillis() / 60_000;
        if (minute != r.eventMinute) {
            r.eventMinute = minute;
            r.eventCounts.clear();
        }
        String key = d.category() + "\n" + d.fields().getOrDefault("event_id", "");
        int[] n = r.eventCounts.computeIfAbsent(key, k -> new int[1]);
        return ++n[0] <= MAX_SAME_EVENT_PER_MINUTE;
    }

    private Map<String, Object> event(Registration r, Draft d) {
        Map<String, Object> e = new LinkedHashMap<>();
        e.put("v", 2);
        e.put("category", d.category());
        e.put("event_uuid", UUID.randomUUID().toString());
        e.put("user_id", installId);
        Object ts = d.fields().get("client_ts");
        e.put("client_ts", ts != null ? ts : System.currentTimeMillis() / 1000);
        e.put("sdk_version", "rainbow-" + platform.sdkKey() + " " + VERSION);
        e.put("platform", Device.platform());
        e.put("os_version", Device.osVersion());
        e.put("manufacturer", "unknown");
        e.put("device", "unknown");
        e.put("engine_version", Text.cap(platform.hostGame() + " " + platform.hostGameVersion(), 64));
        e.put("session_id", sessionId);
        e.put("session_num", r.sessionNum);
        e.put("build", Text.cap(platform.mod(r.modId).map(LoadedMod::version).orElse(""), 64));
        e.put("mod_id", r.modId);
        e.putAll(context);
        if (platform.development() || "development".equals(System.getProperty("rainbow.environment"))) e.put("environment", "development");
        for (int i = 0; i < 3; i++) if (r.dimensions[i] != null) e.put("custom_0" + (i + 1), r.dimensions[i]);
        for (Map.Entry<String, Object> f : d.fields().entrySet()) {
            if (!f.getKey().equals("client_ts")) e.put(f.getKey(), f.getValue());
        }
        if (d.category().equals("error")) {
            Collection<String> words = platform.privateWords();
            e.put("message", Text.cap(Text.scrub(String.valueOf(e.getOrDefault("message", "")), words), 8_192));
            if (!e.containsKey("breadcrumbs")) {
                List<Map<String, Object>> crumbs = r.breadcrumbs.snapshot(words);
                if (crumbs != null && !"crash_report".equals(e.get("error_source"))) e.put("breadcrumbs", crumbs);
            }
        }
        return e;
    }

    /** Sends up to {@code batches} batches from this mod's queue, honoring rate limits and backoff. */
    private void sendSome(Registration r, int batches) {
        if (r.queue == null || r.badKey) return;
        long now = System.currentTimeMillis();
        if (now < r.pausedUntil) return;
        String signingKey = System.getProperty("rainbow.signing_key." + r.modId, r.key);
        int batchSize = BATCH;
        for (int i = 0; i < batches; i++) {
            List<String> lines = r.queue.read();
            if (lines.isEmpty()) return;
            List<String> batch = lines.subList(0, Math.min(batchSize, lines.size()));
            Sender.Result result = sender.send(r.key, signingKey, batch);
            switch (result.outcome()) {
                case DELIVERED -> {
                    r.queue.drop(batch.size());
                    r.backoffMs = 0;
                }
                case RATE_LIMITED -> {
                    // The batch was handled (what's over the limit is dropped server side): never resend it
                    r.queue.drop(batch.size());
                    r.pausedUntil = System.currentTimeMillis() + result.retryAfterSeconds() * 1000;
                    return;
                }
                case TOO_LARGE -> {
                    if (batchSize == 1) {
                        r.queue.drop(1);
                    } else {
                        batchSize = Math.max(1, batchSize / 2);
                    }
                }
                case BAD_KEY -> {
                    r.badKey = true;
                    r.queue.clear();
                    platform.log(true, "Rainbow Analytics: the collector refused " + r.modId + "'s key, so nothing more is sent for it this session. "
                            + "Copy the mod key (rbm_...) from the mod's settings at rainbowanalytics.gg.");
                    return;
                }
                default -> {
                    r.backoffMs = r.backoffMs == 0 ? 15_000 : Math.min(r.backoffMs * 2, 10 * 60_000);
                    r.pausedUntil = System.currentTimeMillis() + r.backoffMs;
                    return;
                }
            }
        }
    }

    // ── Errors nobody reported by hand ────────────────────────────────────────

    /** Crash reports the game wrote since the last look, each sent to the registered mods in its stack. */
    private void scanCrashReports() {
        Path dir = platform.crashReportDir();
        if (dir == null || state == null) return;
        long since = state.getLong("crash_scan_since", startedAt);
        long newest = since;
        for (CrashReports.Crash crash : CrashReports.newSince(dir, since, 5)) {
            newest = Math.max(newest, crash.timeMillis());
            Map<String, Object> f = new LinkedHashMap<>();
            f.put("severity", "critical");
            String message = crash.stack();
            f.put("message", message);
            f.put("error_source", "crash_report");
            if (!crash.description().isEmpty()) f.put("crash_description", Text.cap(crash.description(), 255));
            if (!crash.thread().isEmpty()) f.put("thread", Text.cap(crash.thread(), 128));
            long ageSeconds = crash.timeMillis() / 1000;
            if (System.currentTimeMillis() - crash.timeMillis() < 30L * 86_400_000L) f.put("client_ts", ageSeconds);
            enqueue(new Draft("", "error", f, true, null, crash.attributionText()));
        }
        state.set("crash_scan_since", Long.toString(newest));
    }

    private void installUncaughtHandler() {
        Thread.UncaughtExceptionHandler current = Thread.getDefaultUncaughtExceptionHandler();
        if (current instanceof RainbowHandler) return;
        previousHandler = current;
        Thread.setDefaultUncaughtExceptionHandler(new RainbowHandler(current));
    }

    /** Reports an exception that escaped a thread, to the registered mods in its stack, then passes it on. */
    final class RainbowHandler implements Thread.UncaughtExceptionHandler {
        private final Thread.UncaughtExceptionHandler next;

        RainbowHandler(Thread.UncaughtExceptionHandler next) {
            this.next = next;
        }

        @Override
        public void uncaughtException(Thread thread, Throwable error) {
            try {
                reportUnhandled(error, thread.getName(), "uncaught");
            } catch (Throwable ignored) {
                // Never make an uncaught exception worse
            }
            if (next != null) {
                next.uncaughtException(thread, error);
            } else {
                System.err.print("Exception in thread \"" + thread.getName() + "\" ");
                error.printStackTrace(System.err);
            }
        }
    }

    /** For adapters: an exception the game or loader caught (an event handler threw, a plugin failed). */
    public static void reportUnhandled(Throwable error, String thread, String source) {
        Map<String, Object> f = new LinkedHashMap<>();
        // Logged and carried on: an error. Escaped a thread or crashed: critical.
        f.put("severity", "logged".equals(source) ? "error" : "critical");
        f.put("message", Stacks.format(error));
        f.put("error_source", source);
        if (thread != null) f.put("thread", Text.cap(thread, 128));
        enqueue(new Draft("", "error", f, true, error, null));
    }

    /** For tests: waits until every draft so far is on disk. */
    public void flushToDiskForTests() throws InterruptedException {
        for (int i = 0; i < 200 && (!ready || !DRAFTS.isEmpty()); i++) {
            signal();
            Thread.sleep(25);
        }
        Thread.sleep(50);
    }

    /** For tests: forgets every registration and draft. */
    public static synchronized void resetForTests() {
        Core core = instance;
        if (core != null) core.shutdown();
        instance = null;
        REGISTRATIONS.clear();
        DRAFTS.clear();
        DRAFT_COUNT.set(0);
    }

    static Set<String> ids(Collection<Registration> regs) {
        Set<String> out = new LinkedHashSet<>();
        for (Registration r : regs) out.add(r.modId);
        return out;
    }
}
