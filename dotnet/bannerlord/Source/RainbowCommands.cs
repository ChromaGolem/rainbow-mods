using System.Collections.Generic;
using System.Linq;
using RainbowAnalytics.Mods;
using TaleWorlds.Library;

namespace RainbowAnalytics.Bannerlord
{
    /// <summary>Console commands (Alt + ~): rainbow.status, rainbow.off, rainbow.on, rainbow.ask, rainbow.usage, rainbow.development.</summary>
    public static class RainbowCommands
    {
        [CommandLineFunctionality.CommandLineArgumentFunction("status", "rainbow")]
        public static string Status(List<string> args) => Describe();

        [CommandLineFunctionality.CommandLineArgumentFunction("off", "rainbow")]
        public static string Off(List<string> args) => Set("SendCrashReports", false);

        [CommandLineFunctionality.CommandLineArgumentFunction("on", "rainbow")]
        public static string On(List<string> args) => Set("SendCrashReports", true);

        [CommandLineFunctionality.CommandLineArgumentFunction("ask", "rainbow")]
        public static string Ask(List<string> args) => Toggle("AskBeforeSending", args, "rainbow.ask on|off");

        [CommandLineFunctionality.CommandLineArgumentFunction("usage", "rainbow")]
        public static string Usage(List<string> args) => Toggle("SendUsageEvents", args, "rainbow.usage on|off");

        [CommandLineFunctionality.CommandLineArgumentFunction("development", "rainbow")]
        public static string Development(List<string> args) => Toggle("DevelopmentData", args, "rainbow.development on|off");

        private static string Toggle(string key, List<string> args, string usage)
        {
            string value = args?.FirstOrDefault()?.ToLowerInvariant();
            if (value == "on" || value == "true") return Set(key, true);
            if (value == "off" || value == "false") return Set(key, false);
            return "Usage: " + usage;
        }

        private static string Set(string key, bool value)
        {
            var settings = RainbowSubModule.Settings;
            if (settings == null) return "Rainbow Analytics isn't running.";
            settings.Set(key, value);
            return Describe();
        }

        internal static string Describe()
        {
            var settings = RainbowSubModule.Settings;
            if (settings == null) return "Rainbow Analytics isn't running.";
            var core = settings.Core;
            var mods = RainbowModCore.RegisteredMods;
            return "Rainbow Analytics " + RainbowAnalyticsBannerlordInfo.Version + "\n" +
                   "Error reports: " + (core.CrashReports ? (core.Mode == RainbowConsentMode.Ask ? "ask first" : "on") : "off") + "\n" +
                   "Usage events: " + (core.CrashReports && core.UsageEvents ? "on" : "off") + "\n" +
                   "Development data: " + (settings.Development ? "on" : "off") + "\n" +
                   "Used by: " + (mods.Count == 0 ? "no loaded module" : string.Join(", ", mods.ToArray())) + "\n" +
                   "Settings: " + settings.Path;
        }
    }

    internal static class RainbowAnalyticsBannerlordInfo
    {
        /// <summary>Keep in step with dotnet/Directory.Build.props and RainbowAnalytics/SubModule.xml (tests check).</summary>
        public const string Version = "0.1.0";
    }
}
