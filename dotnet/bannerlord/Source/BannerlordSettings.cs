using System;
using System.Collections.Generic;
using System.IO;
using System.Text;
using RainbowAnalytics.Mods;

namespace RainbowAnalytics.Bannerlord
{
    /// <summary>
    /// The player's switches, in Documents\Mount and Blade II Bannerlord\Configs\RainbowAnalytics\RainbowAnalytics.ini,
    /// beside the game's own config files. The same key names as the Skyrim/Fallout 4 crash reporter's ini,
    /// so a player who has seen one has seen both. Read again whenever the file changes; the console
    /// commands and the notice's "Turn off" button write it. No game types here, so tests can use it.
    /// </summary>
    internal sealed class BannerlordSettings
    {
        internal const string FileName = "RainbowAnalytics.ini";

        private readonly string _path;
        private readonly object _lock = new object();
        private readonly RainbowModSettings _core = new RainbowModSettings();
        private DateTime _readAt = DateTime.MinValue;
        private bool _development;

        public BannerlordSettings(string folder)
        {
            _path = System.IO.Path.Combine(folder, FileName);
        }

        public string Path => _path;

        /// <summary>The switches as the core reads them, refreshed when the file changed.</summary>
        public RainbowModSettings Core
        {
            get { lock (_lock) { Refresh(); return _core; } }
        }

        public bool Development
        {
            get { lock (_lock) { Refresh(); return _development; } }
        }

        /// <summary>Sets one switch and rewrites the file (the console commands and the notice's Turn off button).</summary>
        public void Set(string key, bool value)
        {
            lock (_lock)
            {
                Refresh();
                switch (key)
                {
                    case "SendCrashReports": _core.CrashReports = value; break;
                    case "SendUsageEvents": _core.UsageEvents = value; break;
                    case "AskBeforeSending": _core.Mode = value ? RainbowConsentMode.Ask : RainbowConsentMode.Notice; break;
                    case "DevelopmentData": _development = value; break;
                    default: throw new ArgumentException("Unknown setting " + key);
                }
                Write();
            }
        }

        private void Refresh()
        {
            DateTime stamp;
            try
            {
                if (!File.Exists(_path)) { Write(); return; }
                stamp = File.GetLastWriteTimeUtc(_path);
            }
            catch (Exception) { return; }
            if (stamp == _readAt) return;
            try
            {
                Apply(File.ReadAllText(_path));
                _readAt = stamp;
            }
            catch (Exception) { }
        }

        /// <summary>Reads ini text into the switches. Unknown keys and bad values are ignored, so a typo never turns reporting on.</summary>
        internal void Apply(string text)
        {
            var values = Parse(text);
            _core.CrashReports = Bool(values, "SendCrashReports", true);
            _core.UsageEvents = Bool(values, "SendUsageEvents", true);
            _core.Mode = Bool(values, "AskBeforeSending", false) ? RainbowConsentMode.Ask : RainbowConsentMode.Notice;
            _development = Bool(values, "DevelopmentData", false);
        }

        internal static Dictionary<string, string> Parse(string text)
        {
            var values = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            foreach (string raw in (text ?? "").Split('\n'))
            {
                string line = raw.Trim();
                if (line.Length == 0 || line[0] == ';' || line[0] == '#' || line[0] == '[') continue;
                int equals = line.IndexOf('=');
                if (equals <= 0) continue;
                values[line.Substring(0, equals).Trim()] = line.Substring(equals + 1).Trim();
            }
            return values;
        }

        private static bool Bool(Dictionary<string, string> values, string key, bool fallback)
        {
            if (!values.TryGetValue(key, out string value)) return fallback;
            switch (value.ToLowerInvariant())
            {
                case "true": case "1": case "yes": case "on": return true;
                case "false": case "0": case "no": case "off": return false;
                default: return fallback;
            }
        }

        internal string Render()
        {
            var text = new StringBuilder();
            text.Append("; Rainbow Analytics: error reports for the Bannerlord mods that use it, sent to their authors.\r\n");
            text.Append("; Only errors that run through a mod's own code are sent, with the game and mod versions, your\r\n");
            text.Append("; module list, your OS and a random install id. No names, Steam ids or saves.\r\n");
            text.Append("; Also from the console (Alt + ~): rainbow.status, rainbow.off, rainbow.on\r\n");
            text.Append("[Rainbow Analytics]\r\n");
            text.Append("; false turns everything off\r\n");
            text.Append("SendCrashReports=").Append(_core.CrashReports ? "true" : "false").Append("\r\n");
            text.Append("; the anonymous usage events those mods record (options chosen, features used). Needs SendCrashReports\r\n");
            text.Append("SendUsageEvents=").Append(_core.UsageEvents ? "true" : "false").Append("\r\n");
            text.Append("; true: ask before each report instead of sending after the one-time notice\r\n");
            text.Append("AskBeforeSending=").Append(_core.Mode == RainbowConsentMode.Ask ? "true" : "false").Append("\r\n");
            text.Append("; for mod authors: mark this PC's events as development data, kept out of your mod's reports\r\n");
            text.Append("DevelopmentData=").Append(_development ? "true" : "false").Append("\r\n");
            return text.ToString();
        }

        private void Write()
        {
            try
            {
                Directory.CreateDirectory(System.IO.Path.GetDirectoryName(_path));
                File.WriteAllText(_path, Render());
                _readAt = File.GetLastWriteTimeUtc(_path);
            }
            catch (Exception) { }
        }
    }
}
