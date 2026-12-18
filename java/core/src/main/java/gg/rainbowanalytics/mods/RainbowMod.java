package gg.rainbowanalytics.mods;

import gg.rainbowanalytics.mods.internal.Core;
import gg.rainbowanalytics.mods.internal.Stacks;
import gg.rainbowanalytics.mods.internal.Text;

import java.util.ArrayList;
import java.util.LinkedHashMap;
import java.util.List;
import java.util.Locale;
import java.util.Map;
import java.util.Set;
import java.util.concurrent.ConcurrentHashMap;
import java.util.regex.Pattern;

/**
 * Crash reports and usage stats for your mod, sent to your Rainbow Analytics dashboard.
 *
 * <pre>{@code
 * // In your mod's initializer (Fabric onInitialize, NeoForge mod constructor, Hytale setup()):
 * RainbowMod.register("examplemod", "rbm_your_mod_key");
 *
 * // Anywhere later:
 * RainbowMod.of("examplemod").event("config:hard_mode", 1);
 * RainbowMod.of("examplemod").error(exception);
 * }</pre>
 *
 * <p>Crashes and uncaught exceptions with your mod's code in the stack are reported for you; you
 * never need to catch anything to get crash reports. Every call is safe from any thread, returns at
 * once, and never throws. Players control what is sent in config/rainbow-analytics.toml.
 */
public final class RainbowMod {
    /** The library version, also in each event's sdk_version ("rainbow-fabric 0.1.0"). */
    public static final String VERSION = Core.VERSION;

    private static final Pattern KEY = Pattern.compile("[A-Za-z0-9_]{20,64}");
    private static final Pattern MOD_KEY = Pattern.compile("rbm_[0-9a-f]{32}");
    private static final Pattern NAME = Pattern.compile("[a-z][a-z0-9_]{0,63}");
    private static final Pattern FIELD_KEY = Pattern.compile("[A-Za-z0-9_]{1,64}");
    private static final Map<String, RainbowMod> MODS = new ConcurrentHashMap<>();
    private static final Set<String> WARNED = ConcurrentHashMap.newKeySet();
    private static final RainbowMod NONE = new RainbowMod(null);

    /** Progression event status, as in GameAnalytics. */
    public enum Progression { START, COMPLETE, FAIL }

    /** Error severity, as in the engine SDKs. */
    public enum Severity { DEBUG, INFO, WARNING, ERROR, CRITICAL }

    private final Core.Registration registration;

    private RainbowMod(Core.Registration registration) {
        this.registration = registration;
    }

    /**
     * Turns on crash reports (and, if the player allows them, usage stats) for your mod. Call once,
     * as early as you can.
     *
     * @param modId your mod's id, exactly as in fabric.mod.json, neoforge.mods.toml or your Hytale
     *              manifest ("Group:Name")
     * @param modKey the mod key from your mod's settings on rainbowanalytics.gg ({@code rbm_...}).
     *              It can only send events, so it is safe to ship in your jar.
     */
    public static RainbowMod register(String modId, String modKey) {
        try {
            if (modId == null || modId.isBlank()) {
                warnOnce("no-id", "RainbowMod.register needs your mod id.");
                return NONE;
            }
            if (modKey == null || !KEY.matcher(modKey).matches()) {
                warnOnce("key:" + modId, "RainbowMod.register(\"" + modId + "\", ...): that isn't a mod key. Copy the rbm_... key from your mod's settings.");
                return NONE;
            }
            if (!MOD_KEY.matcher(modKey).matches() && System.getProperty("rainbow.signing_key." + modId) == null) {
                warnOnce("modkey:" + modId, "RainbowMod.register(\"" + modId + "\", ...): mods should use their mod key (rbm_...), "
                        + "never a game's secret key.");
            }
            return MODS.computeIfAbsent(modId, id -> new RainbowMod(Core.register(id, modKey)));
        } catch (Throwable t) {
            return NONE;
        }
    }

    /**
     * The same, taking the mod or plugin object instead of its id: a Hytale {@code JavaPlugin}
     * ({@code register(this, "rbm_...")} in setup()), or a Fabric or NeoForge {@code ModContainer}.
     */
    public static RainbowMod register(Object modOrPlugin, String modKey) {
        return register(idOf(modOrPlugin), modKey);
    }

    /** {@link #of(String)} for a mod or plugin object. */
    public static RainbowMod of(Object modOrPlugin) {
        return of(idOf(modOrPlugin));
    }

    /** "Group:Name" from a Hytale plugin, the mod id from a Fabric or NeoForge ModContainer. */
    static String idOf(Object o) {
        if (o == null) return null;
        if (o instanceof String s) return s;
        try {
            Object id = call(o, "getIdentifier");
            if (id != null) return id.toString();
            id = call(o, "getModId");
            if (id != null) return id.toString();
            Object metadata = call(o, "getMetadata");
            id = metadata == null ? null : call(metadata, "getId");
            if (id != null) return id.toString();
        } catch (Throwable ignored) {
            // Fall through
        }
        warnOnce("idOf:" + o.getClass().getName(), "RainbowMod.register: couldn't read a mod id from " + o.getClass().getName()
                + "; pass your mod id as a string.");
        return null;
    }

    private static Object call(Object target, String method) {
        Class<?> c = target.getClass();
        while (c != null) {
            try {
                java.lang.reflect.Method m = c.getDeclaredMethod(method);
                if (m.getParameterCount() == 0) {
                    m.setAccessible(true);
                    return m.invoke(target);
                }
            } catch (NoSuchMethodException e) {
                c = c.getSuperclass();
                continue;
            } catch (ReflectiveOperationException | RuntimeException e) {
                return null;
            }
            c = c.getSuperclass();
        }
        for (Class<?> i : target.getClass().getInterfaces()) {
            try {
                return i.getMethod(method).invoke(target);
            } catch (ReflectiveOperationException | RuntimeException ignored) {
                // Next interface
            }
        }
        return null;
    }

    /** Your registered mod, from anywhere. Before {@link #register} (or with a bad id) it quietly does nothing. */
    public static RainbowMod of(String modId) {
        RainbowMod mod = modId == null ? null : MODS.get(modId);
        if (mod == null) {
            warnOnce("of:" + modId, "RainbowMod.of(\"" + modId + "\") was called before RainbowMod.register(\"" + modId + "\", key); nothing is sent.");
            return NONE;
        }
        return mod;
    }

    public String id() {
        return registration == null ? "" : registration.modId;
    }

    /** Whether usage stats for your mod are on right now (the player may have turned them off). */
    public boolean usageStatsOn() {
        return registration != null && Core.allowed(registration.modId, false);
    }

    /** Whether crash and error reports for your mod are on right now. */
    public boolean crashReportsOn() {
        return registration != null && Core.allowed(registration.modId, true);
    }

    // ── Usage ─────────────────────────────────────────────────────────────────

    /**
     * A design event: a colon-separated id of up to five parts, like "config:hard_mode" or
     * "boss:ender_dragon:killed". Shown under Events in your dashboard.
     */
    public RainbowMod event(String eventId) {
        return design(eventId, null);
    }

    /** A design event with a number, like {@code event("config:render_distance", 12)}. */
    public RainbowMod event(String eventId, double value) {
        return design(eventId, value);
    }

    private RainbowMod design(String eventId, Double value) {
        if (registration == null) return this;
        try {
            if (eventId == null || eventId.isBlank() || eventId.split(":", -1).length > 5) {
                warnOnce("design:" + eventId, "Rainbow event ids have one to five parts separated by ':' (got \"" + eventId + "\").");
                return this;
            }
            Map<String, Object> f = new LinkedHashMap<>();
            f.put("event_id", Text.cap(eventId, 255));
            if (value != null && Double.isFinite(value)) f.put("value", value);
            send("design", f);
        } catch (Throwable ignored) {
            // Never break the mod
        }
        return this;
    }

    /**
     * A named event with typed fields, like {@code track("structure_found", Map.of("type", "ancient_city", "depth", -52))}.
     * Names are snake_case; values are strings, numbers, booleans or lists of strings.
     */
    public RainbowMod track(String name, Map<String, ?> fields) {
        if (registration == null) return this;
        try {
            if (name == null || !NAME.matcher(name).matches()) {
                warnOnce("track:" + name, "Rainbow event names are snake_case, like structure_found (got \"" + name + "\").");
                return this;
            }
            Map<String, Object> f = new LinkedHashMap<>();
            f.put("event_id", name);
            Map<String, Object> custom = cleanFields(fields);
            Object value = custom.get("value");
            if (value instanceof Number n) f.put("value", n.doubleValue());
            if (!custom.isEmpty()) f.put("custom_fields", custom);
            send("event", f);
        } catch (Throwable ignored) {
            // Never break the mod
        }
        return this;
    }

    /** A progression event, like {@code progression(Progression.COMPLETE, "chapter1", "the_nether")}. One to three parts. */
    public RainbowMod progression(Progression status, String... parts) {
        return progression(status, null, parts);
    }

    /** A progression event with a score. */
    public RainbowMod progression(Progression status, Integer score, String... parts) {
        if (registration == null || status == null) return this;
        try {
            if (parts == null || parts.length < 1 || parts.length > 3) {
                warnOnce("progression", "Progression events take one to three parts.");
                return this;
            }
            String s = switch (status) {
                case START -> "Start";
                case COMPLETE -> "Complete";
                case FAIL -> "Fail";
            };
            Map<String, Object> f = new LinkedHashMap<>();
            f.put("event_id", Text.cap(s + ":" + String.join(":", parts), 255));
            if (score != null) f.put("score", score);
            send("progression", f);
        } catch (Throwable ignored) {
            // Never break the mod
        }
        return this;
    }

    /** One of three custom dimensions (slot 1 to 3) to split every later event by, like a difficulty or a game mode. */
    public RainbowMod dimension(int slot, String value) {
        if (registration == null || slot < 1 || slot > 3) return this;
        registration.dimensions[slot - 1] = value == null || value.isBlank() ? null : Text.cap(value, 64);
        return this;
    }

    // ── Errors ────────────────────────────────────────────────────────────────

    /** Reports an exception you caught, with its stack trace. Uncaught ones and crashes are reported for you. */
    public RainbowMod error(Throwable error) {
        return error(Severity.ERROR, error);
    }

    public RainbowMod error(Severity severity, Throwable error) {
        if (registration == null || error == null) return this;
        try {
            sendError(severity, Stacks.format(error));
        } catch (Throwable ignored) {
            // Never break the mod
        }
        return this;
    }

    /** Reports a problem as text, like {@code error("Couldn't read config/examplemod.json, using defaults")}. */
    public RainbowMod error(String message) {
        return error(Severity.ERROR, message);
    }

    public RainbowMod error(Severity severity, String message) {
        if (registration == null || message == null || message.isBlank()) return this;
        try {
            sendError(severity, message);
        } catch (Throwable ignored) {
            // Never break the mod
        }
        return this;
    }

    private void sendError(Severity severity, String message) {
        Map<String, Object> f = new LinkedHashMap<>();
        f.put("severity", (severity == null ? Severity.ERROR : severity).name().toLowerCase(Locale.ROOT));
        f.put("message", message);
        f.put("error_source", "reported");
        List<Map<String, Object>> crumbs = registration.breadcrumbs.snapshot(List.of());
        if (crumbs != null) f.put("breadcrumbs", crumbs);
        send("error", f);
    }

    /** A note kept for your next error report ("Loaded 12 custom recipes"), not sent on its own. */
    public RainbowMod breadcrumb(String message) {
        return breadcrumb(null, message);
    }

    public RainbowMod breadcrumb(String category, String message) {
        if (registration != null) registration.breadcrumbs.add("custom", "info", message, category);
        return this;
    }

    // ── Internals ─────────────────────────────────────────────────────────────

    private void send(String category, Map<String, Object> fields) {
        Core.enqueue(new Core.Draft(registration.modId, category, fields, false, null, null));
    }

    private static Map<String, Object> cleanFields(Map<String, ?> fields) {
        Map<String, Object> out = new LinkedHashMap<>();
        if (fields == null) return out;
        for (Map.Entry<String, ?> e : fields.entrySet()) {
            if (out.size() >= 50) break;
            String key = e.getKey();
            Object v = e.getValue();
            if (key == null || !FIELD_KEY.matcher(key).matches() || v == null) continue;
            if (v instanceof String s) {
                out.put(key, Text.cap(s, 255));
            } else if (v instanceof Boolean b) {
                out.put(key, b);
            } else if (v instanceof Number n && Double.isFinite(n.doubleValue())) {
                out.put(key, v instanceof Double || v instanceof Float ? (Object) n.doubleValue() : (Object) n.longValue());
            } else if (v instanceof Iterable<?> list) {
                List<String> items = new ArrayList<>();
                for (Object item : list) {
                    if (item instanceof String s && items.size() < 50) items.add(Text.cap(s, 255));
                }
                out.put(key, items);
            } else if (v instanceof Enum<?> en) {
                out.put(key, en.name().toLowerCase(Locale.ROOT));
            }
        }
        return out;
    }

    private static void warnOnce(String key, String message) {
        if (!WARNED.add(key)) return;
        Core core = Core.instance();
        if (core != null) {
            core.platform().log(true, message);
        } else {
            System.err.println("[Rainbow Analytics] " + message);
        }
    }

    /** For tests only. */
    static void resetForTests() {
        MODS.clear();
        WARNED.clear();
        Core.resetForTests();
    }
}
