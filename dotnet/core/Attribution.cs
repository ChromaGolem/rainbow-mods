using System;
using System.Collections;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using System.Reflection;
using System.Text.RegularExpressions;

namespace RainbowAnalytics.Mods
{
    /// <summary>
    /// Decides which registered mods an error belongs to. An error goes to a mod only when that mod's
    /// code is in it: a stack frame in one of its assemblies, a Harmony patch it owns on a method in
    /// the stack, or (for errors the mod logged itself) its log source. Everything else is dropped.
    /// </summary>
    internal static class Attribution
    {
        internal const string ByStack = "stack";
        internal const string ByHarmony = "harmony";
        internal const string ByLogSource = "log_source";
        private const int MaxFrames = 64;

        internal struct Match
        {
            public ModSession Session;
            public string Via;
        }

        public static List<Match> Find(IList<ModSession> sessions, Exception exception, string text, string source)
        {
            var found = new Dictionary<ModSession, string>();
            if (sessions.Count == 0) return new List<Match>();

            if (exception != null)
            {
                foreach (var ex in Chain(exception))
                {
                    StackFrame[] frames;
                    try { frames = new StackTrace(ex, false).GetFrames(); }
                    catch (Exception) { frames = null; }
                    if (frames == null) continue;
                    foreach (var frame in frames.Take(MaxFrames))
                    {
                        MethodBase method = null;
                        try { method = frame.GetMethod(); } catch (Exception) { }
                        if (method != null) Note(found, ByStack, OwnersOf(sessions, AssemblyOf(method)));
                        MethodBase original = HarmonyBridge.OriginalFor(frame) ?? method;
                        if (original != null) Note(found, ByHarmony, PatchOwners(sessions, original));
                    }
                }
                text = (text == null ? "" : text + "\n") + SafeToString(exception);
            }

            if (!string.IsNullOrEmpty(text)) FromText(sessions, text, found);

            if (!string.IsNullOrEmpty(source))
                Note(found, ByLogSource, sessions.Where(s => s.Mod != null && !string.IsNullOrEmpty(s.Mod.LogSource) &&
                                                             string.Equals(s.Mod.LogSource, source.Trim(), StringComparison.OrdinalIgnoreCase)));

            return found.Select(pair => new Match { Session = pair.Key, Via = pair.Value }).ToList();
        }

        // ─── Text stacks (Unity's log, a loader's log line) ───────────

        // "  at Ns.Type.Method (args) [0x00000] in <hash>:0", "Ns.Type:Method(args) (at file:12)",
        // "(wrapper dynamic-method) Ns.Type.DMD<Ns.Type::Method>(...)", "Ns.Type.Method_Patch1 (...)"
        private static readonly Regex FrameLine = new Regex(@"^\s*(?:at\s+)?(?:\(wrapper [^)]*\)\s*)?(?<name>[A-Za-z_<][^\s(]*)\s*\(", RegexOptions.Compiled);
        private static readonly Regex Dmd = new Regex(@"DMD<(?<type>[^:>]+)::(?<method>[^>]+)>", RegexOptions.Compiled);
        private static readonly Regex PatchSuffix = new Regex(@"_Patch\d+$", RegexOptions.Compiled);

        internal static void FromText(IList<ModSession> sessions, string text, Dictionary<ModSession, string> found)
        {
            int frames = 0;
            foreach (string rawLine in text.Split('\n'))
            {
                if (frames >= MaxFrames * 2) break;
                var line = FrameLine.Match(rawLine);
                if (!line.Success) continue;
                frames++;
                string name = line.Groups["name"].Value;

                var dmd = Dmd.Match(name);
                string typeName, methodName;
                if (dmd.Success)
                {
                    typeName = dmd.Groups["type"].Value;
                    methodName = dmd.Groups["method"].Value;
                }
                else if (!Split(name, out typeName, out methodName)) continue;
                methodName = PatchSuffix.Replace(methodName, "");

                // A frame in a registered mod's own code
                Note(found, ByStack, sessions.Where(s => s.HasType(typeName)));

                // A game method that registered mods patch (DMD/_Patch frames are patched methods)
                if (HarmonyBridge.Available)
                {
                    foreach (var method in Types.Methods(typeName, methodName))
                        Note(found, ByHarmony, PatchOwners(sessions, method));
                }
            }
        }

        private static bool Split(string name, out string typeName, out string methodName)
        {
            typeName = methodName = null;
            // Generic arguments ("Type`1[T].Method", "Method[T]") aren't part of the names
            name = Regex.Replace(name, @"\[[^\]]*\]", "");
            int colon = name.LastIndexOf(':');
            int cut = colon > 0 ? colon : name.LastIndexOf('.');
            // ".ctor" / ".cctor": the dot before them belongs to the method name
            if (cut > 0 && name[cut - 1] == '.') cut--;
            if (cut <= 0 || cut >= name.Length - 1) return false;
            typeName = name.Substring(0, cut).Replace('/', '+');
            methodName = name.Substring(cut + 1);
            return true;
        }

        // ─── Helpers ──────────────────────────────────────────────

        /// <summary>
        /// The names a text stack's type may have: Mono writes nested types "Outer+Inner" but .NET
        /// writes "Outer.Inner" (and "Outer.&lt;&gt;c" for lambdas), so the last dots may really be pluses.
        /// </summary>
        internal static IEnumerable<string> NestedCandidates(string typeName)
        {
            string name = typeName.Replace('/', '+');
            // Compiler-made types (lambdas "<>c", iterators "<Run>d__3") live in their outer type's assembly
            int generated = name.IndexOf('<');
            if (generated > 1 && (name[generated - 1] == '.' || name[generated - 1] == '+'))
                name = name.Substring(0, generated - 1);
            yield return name;
            for (int i = 0; i < 3; i++)
            {
                int dot = name.LastIndexOf('.');
                if (dot <= 0) yield break;
                name = name.Substring(0, dot) + "+" + name.Substring(dot + 1);
                yield return name;
            }
        }

        private static IEnumerable<Exception> Chain(Exception exception)
        {
            var seen = new HashSet<Exception>();
            var stack = new Stack<Exception>();
            stack.Push(exception);
            while (stack.Count > 0 && seen.Count < 16)
            {
                var ex = stack.Pop();
                if (ex == null || !seen.Add(ex)) continue;
                yield return ex;
                if (ex is AggregateException aggregate)
                    foreach (var inner in aggregate.InnerExceptions) stack.Push(inner);
                else if (ex is ReflectionTypeLoadException load && load.LoaderExceptions != null)
                    foreach (var inner in load.LoaderExceptions) stack.Push(inner);
                if (ex.InnerException != null) stack.Push(ex.InnerException);
            }
        }

        internal static string SafeToString(Exception exception)
        {
            try { return exception.ToString(); }
            catch (Exception) { return exception.GetType().FullName + ": " + exception.Message; }
        }

        private static Assembly AssemblyOf(MethodBase method)
        {
            try { return method.DeclaringType?.Assembly ?? method.Module?.Assembly; }
            catch (Exception) { return null; }
        }

        private static IEnumerable<ModSession> OwnersOf(IList<ModSession> sessions, Assembly assembly)
        {
            if (assembly == null) return Enumerable.Empty<ModSession>();
            return sessions.Where(s => s.Owns(assembly));
        }

        private static IEnumerable<ModSession> PatchOwners(IList<ModSession> sessions, MethodBase original)
        {
            var owners = HarmonyBridge.PatchesOn(original);
            if (owners.Count == 0) return Enumerable.Empty<ModSession>();
            return sessions.Where(s => owners.Any(p => s.Owns(p.Assembly) || s.HasHarmonyId(p.Owner)));
        }

        private static void Note(Dictionary<ModSession, string> found, string via, IEnumerable<ModSession> sessions)
        {
            foreach (var session in sessions)
                if (!found.ContainsKey(session)) found[session] = via;
        }

        /// <summary>Finds types and methods by the names in a text stack, across every loaded assembly.</summary>
        internal static class Types
        {
            private static readonly Dictionary<string, Type> Cache = new Dictionary<string, Type>();

            public static IEnumerable<MethodBase> Methods(string typeName, string methodName)
            {
                Type type = Find(typeName);
                if (type == null) return Enumerable.Empty<MethodBase>();
                try
                {
                    const BindingFlags all = BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance | BindingFlags.Static | BindingFlags.DeclaredOnly;
                    if (methodName == ".ctor" || methodName == ".cctor")
                        return type.GetConstructors(all).Where(c => c.IsStatic == (methodName == ".cctor")).Cast<MethodBase>().ToList();
                    return type.GetMethods(all).Where(m => m.Name == methodName).Cast<MethodBase>().ToList();
                }
                catch (Exception) { return Enumerable.Empty<MethodBase>(); }
            }

            public static void Clear()
            {
                lock (Cache) Cache.Clear();
            }

            public static Type Find(string typeName)
            {
                lock (Cache)
                {
                    if (Cache.TryGetValue(typeName, out var cached)) return cached;
                    Type found = null;
                    var assemblies = AppDomain.CurrentDomain.GetAssemblies();
                    foreach (string candidate in NestedCandidates(typeName))
                    {
                        foreach (var assembly in assemblies)
                        {
                            try { found = assembly.GetType(candidate, false); }
                            catch (Exception) { }
                            if (found != null) break;
                        }
                        if (found != null) break;
                    }
                    if (Cache.Count > 2000) Cache.Clear();
                    Cache[typeName] = found;
                    return found;
                }
            }
        }
    }

    /// <summary>
    /// Harmony (HarmonyX in BepInEx and MelonLoader, Harmony 2 in SMAPI and RimWorld), found by
    /// reflection so the core references no Harmony build. Every loaded copy is asked.
    /// </summary>
    internal static class HarmonyBridge
    {
        internal struct Patch
        {
            public string Owner;
            public Assembly Assembly;
        }

        private sealed class Copy
        {
            public MethodInfo GetPatchInfo;
            public MethodInfo GetOriginalFromFrame;
        }

        private static List<Copy> _copies;
        private static int _assemblyCount = -1;
        private static readonly string[] PatchLists = { "Prefixes", "Postfixes", "Transpilers", "Finalizers", "ILManipulators" };

        public static bool Available => Copies().Count > 0;

        public static MethodBase OriginalFor(StackFrame frame)
        {
            foreach (var copy in Copies())
            {
                if (copy.GetOriginalFromFrame == null) continue;
                try
                {
                    if (copy.GetOriginalFromFrame.Invoke(null, new object[] { frame }) is MethodBase original) return original;
                }
                catch (Exception) { }
            }
            return null;
        }

        public static List<Patch> PatchesOn(MethodBase method)
        {
            var result = new List<Patch>();
            if (method == null) return result;
            foreach (var copy in Copies())
            {
                object info;
                try { info = copy.GetPatchInfo.Invoke(null, new object[] { method }); }
                catch (Exception) { continue; }
                if (info == null) continue;
                foreach (string list in PatchLists)
                {
                    if (!(Member(info, list) is IEnumerable patches)) continue;
                    foreach (object patch in patches)
                    {
                        if (patch == null) continue;
                        var owner = Member(patch, "owner") as string ?? Member(patch, "Owner") as string;
                        var patchMethod = Member(patch, "PatchMethod") as MethodInfo ?? Member(patch, "patch") as MethodInfo;
                        Assembly assembly = null;
                        try { assembly = patchMethod?.DeclaringType?.Assembly; } catch (Exception) { }
                        result.Add(new Patch { Owner = owner, Assembly = assembly });
                    }
                }
            }
            return result;
        }

        private static object Member(object target, string name)
        {
            try
            {
                var type = target.GetType();
                var field = type.GetField(name, BindingFlags.Public | BindingFlags.Instance);
                if (field != null) return field.GetValue(target);
                var property = type.GetProperty(name, BindingFlags.Public | BindingFlags.Instance);
                return property?.GetValue(target, null);
            }
            catch (Exception) { return null; }
        }

        private static readonly object Lock = new object();

        /// <summary>Lets go of every Harmony copy found (so assemblies can unload).</summary>
        public static void Clear()
        {
            lock (Lock) { _copies = null; _assemblyCount = -1; }
        }

        private static List<Copy> Copies()
        {
            lock (Lock) return FindCopies();
        }

        private static List<Copy> FindCopies()
        {
            Assembly[] assemblies;
            try { assemblies = AppDomain.CurrentDomain.GetAssemblies(); }
            catch (Exception) { return _copies ?? new List<Copy>(); }
            // Harmony may load after the core: look again whenever the assembly list grew
            if (_copies != null && assemblies.Length == _assemblyCount) return _copies;
            var copies = new List<Copy>();
            foreach (var assembly in assemblies)
            {
                Type harmony;
                try { harmony = assembly.GetType("HarmonyLib.Harmony", false); }
                catch (Exception) { continue; }
                if (harmony == null) continue;
                var getPatchInfo = harmony.GetMethod("GetPatchInfo", BindingFlags.Public | BindingFlags.Static, null, new[] { typeof(MethodBase) }, null);
                if (getPatchInfo == null) continue;
                copies.Add(new Copy
                {
                    GetPatchInfo = getPatchInfo,
                    GetOriginalFromFrame = harmony.GetMethod("GetOriginalMethodFromStackframe", BindingFlags.Public | BindingFlags.Static, null, new[] { typeof(StackFrame) }, null),
                });
            }
            _assemblyCount = assemblies.Length;
            _copies = copies;
            return copies;
        }
    }
}
