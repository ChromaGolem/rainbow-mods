using System;
using System.Collections.Generic;
using System.Reflection;

namespace RainbowAnalytics.Mods
{
    /// <summary>
    /// Error reports and analytics for your mod, from Rainbow Analytics. Add the Rainbow Analytics
    /// library mod as a dependency, then register once when your mod loads:
    /// <code>
    /// RainbowMod.Register(this, "rbm_your_mod_key");
    /// RainbowMod.For(this).Event("config:hard_mode", 1);
    /// </code>
    /// Errors whose stack trace runs through your mod's code (or a Harmony patch of yours) are sent to
    /// you; errors in other mods or the game are not. Players see a one-time notice and can turn it off
    /// in the loader's config. Every call is safe from any thread and never throws.
    /// </summary>
    public sealed partial class RainbowMod
    {
        private static readonly object Lock = new object();
        private static readonly Dictionary<Assembly, RainbowMod> ByAssembly = new Dictionary<Assembly, RainbowMod>();
        private static readonly Dictionary<string, RainbowMod> ById = new Dictionary<string, RainbowMod>(StringComparer.OrdinalIgnoreCase);

        /// <summary>
        /// Starts Rainbow for your mod. <paramref name="mod"/> is your plugin / melon / Mod instance
        /// (usually <c>this</c>), or your Assembly. <paramref name="modKey"/> is the key from your mod's
        /// settings on rainbowanalytics.gg (starts with rbm_; it can only send, so it's safe to ship).
        /// Registering again returns the same handle.
        /// </summary>
        public static RainbowMod Register(object mod, string modKey) => Register(mod, modKey, null);

        /// <summary>Starts Rainbow for your mod, overriding what the loader says about it (id, version) or where events go.</summary>
        public static RainbowMod Register(object mod, string modKey, RainbowModOptions options)
        {
            try
            {
                if (mod == null) throw new ArgumentNullException(nameof(mod));
                options = options ?? new RainbowModOptions();
                // The loader's view wins over the object's type: a SMAPI IModInfo or an id string isn't from the mod's assembly
                LoadedMod found = RainbowModCore.TryModFor(mod);
                Assembly assembly = mod is string ? null : AssemblyOf(mod);
                if (found != null && found.Assemblies.Count > 0 && (assembly == null || !found.Assemblies.Contains(assembly)))
                    assembly = found.Assemblies[0];
                string id = !string.IsNullOrEmpty(options.ModId) ? options.ModId : found?.Id ?? (mod as string);
                lock (Lock)
                {
                    if (assembly != null && ByAssembly.TryGetValue(assembly, out var existing)) return existing;
                    if (!string.IsNullOrEmpty(id) && ById.TryGetValue(id, out existing)) return existing;
                    var handle = new RainbowMod(mod, assembly, modKey, options);
                    if (assembly != null) ByAssembly[assembly] = handle;
                    if (!string.IsNullOrEmpty(id)) ById[id] = handle;
                    RainbowModCore.Add(handle);
                    return handle;
                }
            }
            catch (Exception e)
            {
                RainbowModCore.Warn("Register failed: " + e.Message);
                return RainbowMod.Inactive;
            }
        }

        /// <summary>
        /// True once the Rainbow Analytics library mod is running. With an optional (soft) dependency, check
        /// the loader first (BepInEx: Chainloader.PluginInfos.ContainsKey("gg.rainbowanalytics")), because
        /// code that names RainbowMod can't even load when the library isn't installed.
        /// </summary>
        public static bool Available => RainbowModCore.Started;

        /// <summary>Your mod's handle, from the same object (or any object from your assembly) you registered with. A do-nothing handle when it isn't registered.</summary>
        public static RainbowMod For(object mod)
        {
            try
            {
                if (mod is string modId)
                {
                    lock (Lock) return ById.TryGetValue(modId, out var byId) ? byId : RainbowMod.Inactive;
                }
                Assembly assembly = AssemblyOf(mod);
                lock (Lock)
                {
                    if (assembly != null && ByAssembly.TryGetValue(assembly, out var handle)) return handle;
                }
                // An object from the loader rather than the mod (SMAPI's IModInfo): ask the loader whose it is
                string id = RainbowModCore.TryModFor(mod)?.Id;
                lock (Lock) return id != null && ById.TryGetValue(id, out var byLoader) ? byLoader : RainbowMod.Inactive;
            }
            catch (Exception) { return RainbowMod.Inactive; }
        }

        /// <summary>Once the loader named the mod: find the handle by its id and by every assembly of the mod.</summary>
        internal static void Index(RainbowMod handle, IEnumerable<Assembly> assemblies)
        {
            lock (Lock)
            {
                if (!string.IsNullOrEmpty(handle.ModId)) ById[handle.ModId] = handle;
                foreach (var assembly in assemblies)
                    if (assembly != null && !ByAssembly.ContainsKey(assembly)) ByAssembly[assembly] = handle;
            }
        }

        internal static void ForgetAll()
        {
            lock (Lock) { ByAssembly.Clear(); ById.Clear(); }
        }

        private static Assembly AssemblyOf(object mod)
        {
            if (mod == null) return null;
            if (mod is Assembly assembly) return assembly;
            if (mod is Type type) return type.Assembly;
            return mod.GetType().Assembly;
        }
    }

    /// <summary>Optional settings for <see cref="RainbowMod.Register(object, string, RainbowModOptions)"/>.</summary>
    public sealed class RainbowModOptions
    {
        /// <summary>Your mod's public id, when the loader's (GUID, melon name, UniqueID) isn't the one you want reported.</summary>
        public string ModId;

        /// <summary>Your mod's version, when the loader's isn't right. Reported as the build.</summary>
        public string Version;

        /// <summary>Rainbow's address. Leave empty.</summary>
        public string Host;

        /// <summary>
        /// Only for testing with an ordinary game's keys on your own machine. Never ship a secret key in a mod:
        /// mod keys (rbm_...) need none.
        /// </summary>
        public string SecretKey;
    }

    // Your mod's handle: what Register and For return
    public sealed partial class RainbowMod
    {
        internal static readonly RainbowMod Inactive = new RainbowMod();

        internal readonly object Owner;
        internal readonly Assembly Assembly;
        internal readonly string Key;
        internal readonly RainbowModOptions Options;
        internal ModSession Session;

        private RainbowMod() { Options = new RainbowModOptions(); }

        internal RainbowMod(object owner, Assembly assembly, string key, RainbowModOptions options)
        {
            Owner = owner;
            Assembly = assembly;
            Key = (key ?? "").Trim();
            Options = options;
            ModId = options.ModId;
            Version = options.Version;
        }

        /// <summary>Your mod's id, as reported.</summary>
        public string ModId { get; internal set; }

        /// <summary>Your mod's version, as reported.</summary>
        public string Version { get; internal set; }

        /// <summary>True when this handle sends: registered with a valid key, the library is running and the player hasn't turned Rainbow off.</summary>
        public bool Active => Session != null && Session.CanSend(usage: false);

        /// <summary>A design event ("config:hard_mode", "item:crafted:lantern"), with an optional value and fields.</summary>
        public void Event(string eventId, double? value = null, IDictionary<string, object> fields = null) =>
            Session?.Usage(c => c.TrackDesign(eventId, value, fields));

        /// <summary>The same as <see cref="Event"/>: GameAnalytics calls these design events.</summary>
        public void Design(string eventId, double? value = null, IDictionary<string, object> fields = null) => Event(eventId, value, fields);

        /// <summary>A progression event (start, complete or fail a level, a run, a quest), up to three parts deep.</summary>
        public void Progression(ProgressionStatus status, string part1, string part2 = null, string part3 = null, int? score = null,
                                IDictionary<string, object> fields = null) =>
            Session?.Usage(c => c.TrackProgression((RainbowAnalyticsSDK.RAProgressionStatus)((int)status + 1), part1, part2, part3, score, fields));

        /// <summary>Reports an exception for your mod (no attribution check: you're saying it's yours).</summary>
        public void Error(Exception exception) => Session?.ReportOwn(exception, null);

        /// <summary>Reports an error message for your mod.</summary>
        public void Error(string message) => Session?.ReportOwn(null, message);

        /// <summary>A note sent with your mod's next errors: "Opened the shop", "Loaded save 3".</summary>
        public void Breadcrumb(string text) => Session?.Breadcrumb(text);

        /// <summary>Sets custom dimension 1, 2 or 3 (custom_01..03) on later events. Null clears it.</summary>
        public void SetDimension(int slot, string value) => Session?.Do(c => c.SetDimension(slot, value));

        public override string ToString() => "RainbowMod(" + (ModId ?? "inactive") + ")";
    }
}
