using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using RainbowAnalytics.Mods;

namespace RainbowAnalytics.Bannerlord
{
    /// <summary>A module from SubModule.xml, as plain data (no game types, so tests can build them).</summary>
    internal sealed class ModuleEntry
    {
        public string Id;
        public string Name;
        public string Version;
        public string FolderPath;
        public bool IsOfficial;
        /// <summary>Every DLLName and extra Assemblies entry in its SubModules.</summary>
        public List<string> DllNames = new List<string>();
    }

    /// <summary>
    /// Matches loaded assemblies to the modules that shipped them: a module's code is every assembly
    /// whose file sits under the module's folder (bin\Win64_Shipping_Client\ or the Xbox
    /// bin\Gaming.Desktop.x64_Shipping_Client\), or whose file name a SubModule names.
    /// </summary>
    internal static class ModuleIndex
    {
        public static List<LoadedMod> Build(IEnumerable<ModuleEntry> modules, IEnumerable<Assembly> loaded)
        {
            var assemblies = loaded.Where(a => !a.IsDynamic).Select(a => new { Assembly = a, Path = LocationOf(a) }).ToList();
            var result = new List<LoadedMod>();
            foreach (var module in modules)
            {
                if (module == null || string.IsNullOrEmpty(module.Id)) continue;
                var mod = new LoadedMod
                {
                    Id = module.Id,
                    Name = string.IsNullOrEmpty(module.Name) ? module.Id : module.Name,
                    Version = CleanVersion(module.Version),
                    LogSource = module.Id,
                };
                mod.HarmonyIds.Add(module.Id);
                // Official modules (Native, SandBox, StoryMode, the DLCs) are listed but own no code for attribution:
                // every stack runs through them
                if (!module.IsOfficial)
                {
                    string folder = NormalizeFolder(module.FolderPath);
                    var names = new HashSet<string>(module.DllNames.Where(n => !string.IsNullOrEmpty(n)).Select(n => Path.GetFileName(n)), StringComparer.OrdinalIgnoreCase);
                    foreach (var a in assemblies)
                    {
                        if (string.IsNullOrEmpty(a.Path)) continue;
                        bool inFolder = folder != null && a.Path.StartsWith(folder, StringComparison.OrdinalIgnoreCase);
                        // A DLLName only counts when the file is in this module's folder or the module has no folder we know
                        bool named = names.Contains(Path.GetFileName(a.Path)) && (folder == null || inFolder);
                        if ((inFolder || named) && !mod.Assemblies.Contains(a.Assembly) && !IsRainbow(a.Assembly)) mod.Assemblies.Add(a.Assembly);
                    }
                }
                result.Add(mod);
            }
            return result;
        }

        /// <summary>The module an object belongs to: its MBSubModuleBase (or any object, type or Assembly from its code), or its module id.</summary>
        public static LoadedMod Find(IEnumerable<LoadedMod> mods, object mod)
        {
            if (mod == null) return null;
            if (mod is string id) return mods.FirstOrDefault(m => string.Equals(m.Id, id, StringComparison.OrdinalIgnoreCase));
            Assembly assembly = mod as Assembly ?? (mod as Type)?.Assembly ?? mod.GetType().Assembly;
            return mods.FirstOrDefault(m => m.Assemblies.Contains(assembly));
        }

        /// <summary>"v1.2.3.0" (ApplicationVersion) → "1.2.3"; "e1.8.0" → "e1.8.0"; null → "".</summary>
        public static string CleanVersion(string version)
        {
            if (string.IsNullOrEmpty(version)) return "";
            version = version.Trim();
            if (version.Length > 1 && version[0] == 'v' && char.IsDigit(version[1])) version = version.Substring(1);
            // Bannerlord prints a trailing ".0" change set on module versions; drop it when it's exactly that
            var parts = version.Split('.');
            if (parts.Length == 4 && parts[3] == "0") version = string.Join(".", parts.Take(3).ToArray());
            return version;
        }

        private static bool IsRainbow(Assembly assembly)
        {
            string name = assembly.GetName().Name;
            return name == "RainbowAnalytics.Mods" || name == "RainbowAnalytics.Bannerlord";
        }

        private static string LocationOf(Assembly assembly)
        {
            try { return string.IsNullOrEmpty(assembly.Location) ? null : Path.GetFullPath(assembly.Location); }
            catch (Exception) { return null; }
        }

        private static string NormalizeFolder(string folder)
        {
            if (string.IsNullOrEmpty(folder)) return null;
            try
            {
                string full = Path.GetFullPath(folder).TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
                return full + Path.DirectorySeparatorChar;
            }
            catch (Exception) { return null; }
        }
    }
}
