using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Text.RegularExpressions;
using RainbowAnalytics.Mods;

namespace RainbowAnalytics.KSP
{
    /// <summary>
    /// KSP has no mod manifest: a mod is a folder under GameData (MechJeb2, KerbalEngineer...), sometimes
    /// with a KSP-AVC .version file, and plugins are any dlls inside it. Root-level dlls such as
    /// ModuleManager.4.2.3.dll are mods of their own. No game types here, so tests can use it.
    /// </summary>
    internal static class GameDataIndex
    {
        /// <summary>Squad's own folders: listed with the game's version, owning no plugin code.</summary>
        private static readonly HashSet<string> Stock = new HashSet<string>(StringComparer.OrdinalIgnoreCase) { "Squad", "SquadExpansion" };

        public static List<LoadedMod> Build(string gameData, IEnumerable<KeyValuePair<Assembly, string>> plugins, string gameVersion)
        {
            var result = new List<LoadedMod>();
            if (string.IsNullOrEmpty(gameData) || !Directory.Exists(gameData)) return result;
            string root = Path.GetFullPath(gameData).TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar) + Path.DirectorySeparatorChar;
            var loaded = plugins.Where(p => p.Key != null && !string.IsNullOrEmpty(p.Value))
                                .Select(p => new { Assembly = p.Key, Path = Full(p.Value) })
                                .Where(p => p.Path != null).ToList();

            foreach (string dir in Directory.GetDirectories(root).OrderBy(d => d, StringComparer.OrdinalIgnoreCase))
            {
                string id = Path.GetFileName(dir);
                var mod = new LoadedMod { Id = id, Name = id, LogSource = id };
                string prefix = dir.TrimEnd(Path.DirectorySeparatorChar) + Path.DirectorySeparatorChar;
                if (!Stock.Contains(id))
                    foreach (var p in loaded.Where(p => p.Path.StartsWith(prefix, StringComparison.OrdinalIgnoreCase)))
                        if (!IsRainbow(p.Assembly)) mod.Assemblies.Add(p.Assembly);
                var avc = ReadVersionFile(dir);
                if (avc.Name != null) mod.Name = avc.Name;
                mod.Version = Stock.Contains(id) ? gameVersion : avc.Version ?? mod.Assemblies.Select(VersionOf).FirstOrDefault(v => v != null) ?? "";
                mod.HarmonyIds.Add(id);
                result.Add(mod);
            }
            // Loose dlls in GameData itself (Module Manager, some libraries)
            foreach (var p in loaded.Where(p => string.Equals(Path.GetDirectoryName(p.Path) + Path.DirectorySeparatorChar, root, StringComparison.OrdinalIgnoreCase)))
            {
                string id = Regex.Replace(Path.GetFileNameWithoutExtension(p.Path), @"(\.\d+)+$", "");
                if (result.Any(m => string.Equals(m.Id, id, StringComparison.OrdinalIgnoreCase))) continue;
                var mod = new LoadedMod { Id = id, Name = id, LogSource = id, Version = VersionOf(p.Assembly) ?? "" };
                mod.Assemblies.Add(p.Assembly);
                result.Add(mod);
            }
            return result;
        }

        /// <summary>The mod an object belongs to: its addon or part module (or any object, type or Assembly from its plugin), or its GameData folder name.</summary>
        public static LoadedMod Find(IEnumerable<LoadedMod> mods, object mod)
        {
            if (mod == null) return null;
            if (mod is string id) return mods.FirstOrDefault(m => string.Equals(m.Id, id, StringComparison.OrdinalIgnoreCase));
            Assembly assembly = mod as Assembly ?? (mod as Type)?.Assembly ?? mod.GetType().Assembly;
            return mods.FirstOrDefault(m => m.Assemblies.Contains(assembly));
        }

        /// <summary>
        /// The mod a log line names: KSP mods prefix their lines with "[ModName]". The name is matched to a
        /// GameData folder, or to the name of one of a mod's plugin dlls. Null when it names none.
        /// </summary>
        public static string SourceOf(string message, IEnumerable<LoadedMod> mods)
        {
            if (string.IsNullOrEmpty(message) || message[0] != '[') return null;
            int end = message.IndexOf(']');
            if (end <= 1 || end > 64) return null;
            string name = message.Substring(1, end - 1).Trim();
            foreach (var mod in mods)
            {
                if (string.Equals(mod.Id, name, StringComparison.OrdinalIgnoreCase) || string.Equals(mod.Name, name, StringComparison.OrdinalIgnoreCase))
                    return mod.LogSource;
                if (mod.Assemblies.Any(a => string.Equals(a.GetName().Name, name, StringComparison.OrdinalIgnoreCase))) return mod.LogSource;
            }
            return null;
        }

        /// <summary>NAME and VERSION from the first KSP-AVC .version file in a mod folder (up to three levels deep).</summary>
        internal static (string Name, string Version) ReadVersionFile(string dir)
        {
            try
            {
                string file = Find(dir, 0);
                return file == null ? (null, null) : ParseVersionFile(File.ReadAllText(file));
            }
            catch (Exception) { return (null, null); }
        }

        private static string Find(string dir, int depth)
        {
            string file = Directory.GetFiles(dir, "*.version").OrderBy(f => f, StringComparer.OrdinalIgnoreCase).FirstOrDefault();
            if (file != null || depth >= 2) return file;
            foreach (string sub in Directory.GetDirectories(dir).OrderBy(d => d, StringComparer.OrdinalIgnoreCase))
            {
                if (Path.GetFileName(sub).Equals("PluginData", StringComparison.OrdinalIgnoreCase)) continue;
                file = Find(sub, depth + 1);
                if (file != null) return file;
            }
            return null;
        }

        /// <summary>KSP-AVC JSON: "NAME": "...", "VERSION": {"MAJOR":1,"MINOR":2,"PATCH":3,"BUILD":0} or "VERSION": "1.2.3".</summary>
        internal static (string Name, string Version) ParseVersionFile(string json)
        {
            string name = null, version = null;
            var n = Regex.Match(json ?? "", "\"NAME\"\\s*:\\s*\"([^\"]*)\"", RegexOptions.IgnoreCase);
            if (n.Success && n.Groups[1].Value.Trim().Length > 0) name = n.Groups[1].Value.Trim();
            var v = Regex.Match(json ?? "", "\"VERSION\"\\s*:\\s*(\\{[^}]*\\}|\"[^\"]*\")", RegexOptions.IgnoreCase);
            if (v.Success)
            {
                string value = v.Groups[1].Value;
                if (value.StartsWith("\"")) version = value.Trim('"').Trim();
                else
                {
                    var parts = new[] { "MAJOR", "MINOR", "PATCH", "BUILD" }
                        .Select(k => Regex.Match(value, "\"" + k + "\"\\s*:\\s*(\\d+)", RegexOptions.IgnoreCase))
                        .TakeWhile(m => m.Success).Select(m => m.Groups[1].Value).ToList();
                    // A trailing BUILD of 0 is noise
                    if (parts.Count == 4 && parts[3] == "0") parts.RemoveAt(3);
                    if (parts.Count > 0) version = string.Join(".", parts.ToArray());
                }
                if (version == "") version = null;
            }
            return (name, version);
        }

        private static string VersionOf(Assembly assembly)
        {
            try
            {
                var info = assembly.GetCustomAttributes(typeof(AssemblyInformationalVersionAttribute), false).OfType<AssemblyInformationalVersionAttribute>().FirstOrDefault()?.InformationalVersion;
                if (!string.IsNullOrEmpty(info)) { int plus = info.IndexOf('+'); return plus > 0 ? info.Substring(0, plus) : info; }
                var file = assembly.GetCustomAttributes(typeof(AssemblyFileVersionAttribute), false).OfType<AssemblyFileVersionAttribute>().FirstOrDefault()?.Version;
                if (!string.IsNullOrEmpty(file)) return file;
                return assembly.GetName().Version?.ToString();
            }
            catch (Exception) { return null; }
        }

        private static bool IsRainbow(Assembly assembly)
        {
            string name = assembly.GetName().Name;
            return name == "RainbowAnalytics.Mods" || name == "RainbowAnalytics.KSP";
        }

        private static string Full(string path)
        {
            try { return Path.GetFullPath(path); }
            catch (Exception) { return null; }
        }
    }
}
