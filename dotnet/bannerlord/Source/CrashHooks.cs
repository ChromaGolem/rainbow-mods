using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using RainbowAnalytics.Mods;

namespace RainbowAnalytics.Bannerlord
{
    /// <summary>
    /// Bannerlord's engine calls into C# through a few entry points (the application tick, the scene
    /// script ticks). An exception that escapes one of them is a crash: the game shows its crash window
    /// and closes. A Harmony finalizer on each entry point sees that exception first, hands it to
    /// <see cref="OnException"/> and passes it on unchanged, so the game (and BLSE's or ButterLib's
    /// exception window) behaves exactly as before.
    ///
    /// Harmony is used by reflection: Bannerlord.Harmony is an optional dependency, and whichever
    /// Harmony 2.x it ships works. Without Harmony only AppDomain's unhandled-exception event is left.
    /// No game types here, so tests can patch stand-in methods with real Harmony.
    /// </summary>
    internal static class CrashHooks
    {
        internal const string HarmonyId = "gg.rainbowanalytics";

        /// <summary>The engine's entry points into C#, by type and method name. Names a version lacks are skipped.</summary>
        internal static readonly string[][] EntryPoints =
        {
            new[] { "TaleWorlds.DotNet.Managed, TaleWorlds.DotNet", "ApplicationTick" },
            new[] { "TaleWorlds.DotNet.Managed, TaleWorlds.DotNet", "ApplicationTickLight" },
            new[] { "TaleWorlds.Engine.ManagedScriptHolder, TaleWorlds.Engine", "TickComponents*" },
        };

        /// <summary>Called with each crashing exception once, on the thread that threw.</summary>
        internal static Action<Exception> OnException;

        [ThreadStatic] private static Exception _last;

        /// <summary>The methods <see cref="EntryPoints"/> name that exist in this game version.</summary>
        internal static List<MethodBase> FindEntryPoints(IEnumerable<string[]> names = null)
        {
            var found = new List<MethodBase>();
            foreach (var entry in names ?? EntryPoints)
            {
                Type type = FindType(entry[0]);
                if (type == null) continue;
                string name = entry[1];
                bool prefix = name.EndsWith("*", StringComparison.Ordinal);
                if (prefix) name = name.Substring(0, name.Length - 1);
                const BindingFlags all = BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Static | BindingFlags.Instance | BindingFlags.DeclaredOnly;
                foreach (var method in type.GetMethods(all))
                {
                    if (method.IsAbstract || method.IsGenericMethodDefinition) continue;
                    if (prefix ? method.Name.StartsWith(name, StringComparison.Ordinal) : method.Name == name) found.Add(method);
                }
            }
            return found;
        }

        /// <summary>Patches each method with the finalizer. Returns how many were patched; 0 when Harmony isn't loaded.</summary>
        internal static int Install(IEnumerable<MethodBase> targets, Action<string> warn)
        {
            Assembly harmonyAssembly = AppDomain.CurrentDomain.GetAssemblies().FirstOrDefault(a => a.GetName().Name == "0Harmony");
            if (harmonyAssembly == null) return 0;
            Type harmonyType = harmonyAssembly.GetType("HarmonyLib.Harmony", false);
            Type methodType = harmonyAssembly.GetType("HarmonyLib.HarmonyMethod", false);
            if (harmonyType == null || methodType == null) return 0;
            // Harmony.Patch(MethodBase original, HarmonyMethod prefix, postfix, transpiler, finalizer[, ilmanipulator])
            MethodInfo patch = harmonyType.GetMethods(BindingFlags.Public | BindingFlags.Instance)
                .Where(m => m.Name == "Patch")
                .Select(m => new { Method = m, Parameters = m.GetParameters() })
                .Where(m => m.Parameters.Length >= 5 && m.Parameters[0].ParameterType == typeof(MethodBase) &&
                            m.Parameters.Any(p => p.Name == "finalizer" && p.ParameterType == methodType))
                .OrderBy(m => m.Parameters.Length)
                .Select(m => m.Method)
                .FirstOrDefault();
            ConstructorInfo methodCtor = methodType.GetConstructor(new[] { typeof(MethodInfo) });
            if (patch == null || methodCtor == null) return 0;

            object harmony = Activator.CreateInstance(harmonyType, HarmonyId);
            object finalizer = methodCtor.Invoke(new object[] { typeof(CrashHooks).GetMethod(nameof(Finalizer), BindingFlags.NonPublic | BindingFlags.Static) });
            int patched = 0;
            foreach (var target in targets)
            {
                var arguments = patch.GetParameters()
                    .Select((p, i) => i == 0 ? target : p.Name == "finalizer" ? finalizer : (p.HasDefaultValue ? p.DefaultValue : null))
                    .ToArray();
                try
                {
                    patch.Invoke(harmony, arguments);
                    patched++;
                }
                catch (Exception e)
                {
                    warn?.Invoke("Couldn't watch " + target.DeclaringType?.Name + "." + target.Name + ": " + (e.InnerException ?? e).Message);
                }
            }
            return patched;
        }

        /// <summary>
        /// What the module does with a crash: report it as critical, then send at once (up to 2.5 seconds),
        /// because the game closes after its crash window and nothing would be sent later.
        /// </summary>
        internal static void ReportCrash(Exception exception)
        {
            RainbowModCore.ReportException(exception, null, fatal: true);
            RainbowModCore.Quit();
        }

        /// <summary>Harmony finalizer: sees the exception (null when none) and returns it unchanged, so it still propagates.</summary>
        private static Exception Finalizer(Exception __exception)
        {
            if (__exception == null || ReferenceEquals(__exception, _last)) return __exception;
            _last = __exception;
            try { OnException?.Invoke(__exception); }
            catch (Exception) { }
            return __exception;
        }

        private static Type FindType(string assemblyQualifiedName)
        {
            try
            {
                Type type = Type.GetType(assemblyQualifiedName, false);
                if (type != null) return type;
                string[] parts = assemblyQualifiedName.Split(',');
                string assemblyName = parts.Length > 1 ? parts[1].Trim() : null;
                foreach (var assembly in AppDomain.CurrentDomain.GetAssemblies())
                    if (assemblyName == null || assembly.GetName().Name == assemblyName)
                    {
                        type = assembly.GetType(parts[0].Trim(), false);
                        if (type != null) return type;
                    }
            }
            catch (Exception) { }
            return null;
        }
    }
}
