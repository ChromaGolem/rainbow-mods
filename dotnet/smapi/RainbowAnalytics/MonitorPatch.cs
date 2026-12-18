using System;
using System.Reflection;
using HarmonyLib;
using RainbowAnalytics.Mods;
using StardewModdingAPI;

namespace RainbowAnalytics.Smapi
{
    /// <summary>
    /// Sees every ERROR line written to the SMAPI log, with the id of the mod that wrote it.
    ///
    /// That covers how errors surface in Stardew modding: SMAPI catches an exception in a mod's event
    /// handler and logs "This mod failed in the GameLoop.UpdateTicked event" under that mod's name;
    /// mods log their own caught exceptions with Monitor.Log(..., LogLevel.Error); and SMAPI logs game
    /// loop crashes and unhandled exceptions under its own name with the full stack. Each line goes to
    /// the core with the writer's mod id, and the core keeps only what belongs to a mod that registered
    /// with Rainbow (by that id, or by a registered mod's code in the stack).
    ///
    /// One postfix on SMAPI's Monitor.Log/LogOnce, which run after the line is written, so SMAPI's
    /// own logging never changes. If a SMAPI update renames them, this logs a TRACE line and mods'
    /// explicit Error() calls still work.
    /// </summary>
    internal static class MonitorPatch
    {
        internal const string OwnId = "ChromaGolem.RainbowAnalytics";
        private static PropertyInfo _modId;
        [ThreadStatic] private static bool _inside;

        public static bool Apply(Harmony harmony, IMonitor monitor)
        {
            try
            {
                Type type = typeof(IMonitor).Assembly.GetType("StardewModdingAPI.Framework.Monitor", true);
                _modId = type.GetProperty("ModId", BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance);
                var postfix = new HarmonyMethod(typeof(MonitorPatch), nameof(AfterLog));
                int patched = 0;
                foreach (string name in new[] { "Log", "LogOnce" })
                {
                    MethodInfo method = AccessTools.Method(type, name, new[] { typeof(string), typeof(LogLevel) });
                    if (method == null)
                        continue;
                    harmony.Patch(method, postfix: postfix);
                    patched++;
                }
                if (patched == 0)
                    throw new MissingMethodException(type.FullName, "Log");
                return true;
            }
            catch (Exception ex)
            {
                monitor.Log($"Couldn't watch the SMAPI log for errors ({ex.GetBaseException().Message}); only errors mods report themselves will be sent.", LogLevel.Trace);
                return false;
            }
        }

        private static void AfterLog(object __instance, string message, LogLevel level)
        {
            if (level != LogLevel.Error || _inside || string.IsNullOrEmpty(message))
                return;
            _inside = true;
            try
            {
                string source = _modId?.GetValue(__instance) as string;
                if (string.Equals(source, OwnId, StringComparison.OrdinalIgnoreCase))
                    return;
                Forward(message, source);
            }
            catch (Exception)
            {
                // never let error reporting break logging
            }
            finally
            {
                _inside = false;
            }
        }

        /// <summary>Splits SMAPI's "message\n   at ..." text into the message and its stack for the core.</summary>
        internal static void Forward(string message, string source)
        {
            SplitStack(message, out string text, out string stack);
            Sink(text, stack, source);
        }

        /// <summary>Where error lines go: the core (tests swap it).</summary>
        internal static Action<string, string, string> Sink = (text, stack, source) => RainbowModCore.ReportLog(text, stack, source);

        internal static void SplitStack(string message, out string text, out string stack)
        {
            int at = message.IndexOf("\n   at ", StringComparison.Ordinal);
            if (at < 0)
                at = message.IndexOf("\n  at ", StringComparison.Ordinal);
            if (at < 0)
            {
                text = message;
                stack = null;
                return;
            }
            text = message.Substring(0, at).TrimEnd('\r');
            stack = message.Substring(at + 1);
        }
    }
}
