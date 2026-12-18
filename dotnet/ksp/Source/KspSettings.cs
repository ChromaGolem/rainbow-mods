using System;
using System.Collections.Generic;
using System.IO;
using System.Text;
using RainbowAnalytics.Mods;

namespace RainbowAnalytics.KSP
{
    /// <summary>
    /// The player's switches, in GameData/RainbowAnalytics/PluginData/RainbowAnalytics.cfg (KSP's config
    /// node format; PluginData is where KSP mods keep settings, and Module Manager leaves it alone). Read
    /// again whenever the file changes; the toolbar button and the notice's "Turn off" write it. No game
    /// types here, so tests can use it.
    /// </summary>
    internal sealed class KspSettings
    {
        internal const string FileName = "RainbowAnalytics.cfg";

        private readonly string _path;
        private readonly object _lock = new object();
        private readonly RainbowModSettings _core = new RainbowModSettings();
        private DateTime _readAt = DateTime.MinValue;
        private bool _development;

        public KspSettings(string folder)
        {
            _path = System.IO.Path.Combine(folder, FileName);
        }

        public string Path => _path;

        public RainbowModSettings Core
        {
            get { lock (_lock) { Refresh(); return _core; } }
        }

        public bool Development
        {
            get { lock (_lock) { Refresh(); return _development; } }
        }

        public void Set(string key, bool value)
        {
            lock (_lock)
            {
                Refresh();
                switch (key)
                {
                    case "sendCrashReports": _core.CrashReports = value; break;
                    case "sendUsageEvents": _core.UsageEvents = value; break;
                    case "askBeforeSending": _core.Mode = value ? RainbowConsentMode.Ask : RainbowConsentMode.Notice; break;
                    case "developmentData": _development = value; break;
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

        /// <summary>Reads the cfg's key = value lines. Unknown keys and bad values are ignored, so a typo never turns reporting on.</summary>
        internal void Apply(string text)
        {
            var values = Parse(text);
            _core.CrashReports = Bool(values, "sendCrashReports", true);
            _core.UsageEvents = Bool(values, "sendUsageEvents", true);
            _core.Mode = Bool(values, "askBeforeSending", false) ? RainbowConsentMode.Ask : RainbowConsentMode.Notice;
            _development = Bool(values, "developmentData", false);
        }

        internal static Dictionary<string, string> Parse(string text)
        {
            var values = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            foreach (string raw in (text ?? "").Split('\n'))
            {
                string line = raw;
                int comment = line.IndexOf("//", StringComparison.Ordinal);
                if (comment >= 0) line = line.Substring(0, comment);
                line = line.Trim();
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
            text.Append("// Rainbow Analytics: error reports for the KSP mods that use it, sent to their authors.\n");
            text.Append("// Only errors whose stack trace runs through a mod's own plugin are sent, with the KSP and mod\n");
            text.Append("// versions, your GameData folder list, your OS and a random install id. No names, saves or craft.\n");
            text.Append("// Also from the Rainbow Analytics button on the Space Center toolbar.\n");
            text.Append("RAINBOW_ANALYTICS\n{\n");
            text.Append("\t// False turns everything off\n");
            text.Append("\tsendCrashReports = ").Append(_core.CrashReports ? "True" : "False").Append('\n');
            text.Append("\t// the anonymous usage events those mods record. Needs sendCrashReports\n");
            text.Append("\tsendUsageEvents = ").Append(_core.UsageEvents ? "True" : "False").Append('\n');
            text.Append("\t// True: ask before each report instead of sending after the one-time notice\n");
            text.Append("\taskBeforeSending = ").Append(_core.Mode == RainbowConsentMode.Ask ? "True" : "False").Append('\n');
            text.Append("\t// for mod authors: mark this install's events as development data\n");
            text.Append("\tdevelopmentData = ").Append(_development ? "True" : "False").Append('\n');
            text.Append("}\n");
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
