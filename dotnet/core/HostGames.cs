using System;
using System.Collections.Generic;
using System.Text.RegularExpressions;

namespace RainbowAnalytics.Mods
{
    /// <summary>
    /// The host game's slug, as its /mods/&lt;game&gt; page names it, from what the loader sees (the
    /// game's process or Unity product name). Unknown games get their name as a slug.
    /// </summary>
    public static class HostGames
    {
        private static readonly Dictionary<string, string> Known = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
        {
            ["Lethal Company"] = "lethal-company",
            ["REPO"] = "repo",
            ["R.E.P.O."] = "repo",
            ["Risk of Rain 2"] = "risk-of-rain-2",
            ["valheim"] = "valheim",
            ["PEAK"] = "peak",
            ["Hollow Knight Silksong"] = "silksong",
            ["Hollow Knight"] = "hollow-knight",
            ["Schedule I"] = "schedule-i",
            ["Content Warning"] = "content-warning",
            ["Muck"] = "muck",
            ["BONELAB"] = "bonelab",
            ["VRChat"] = "vrchat",
            ["Inscryption"] = "inscryption",
            ["Dyson Sphere Program"] = "dyson-sphere-program",
            ["Subnautica"] = "subnautica",
            ["Outward"] = "outward",
            ["Lobotomy Corporation"] = "lobotomy-corporation",
            ["Cult Of The Lamb"] = "cult-of-the-lamb",
            ["Stardew Valley"] = "stardew-valley",
            ["RimWorldWin64"] = "rimworld",
            ["RimWorld"] = "rimworld",
            ["tModLoader"] = "terraria",
            ["Terraria"] = "terraria",
        };

        /// <summary>"Lethal Company" → "lethal-company"; an unknown "My Game.exe" → "my-game".</summary>
        public static string SlugFor(string name)
        {
            if (string.IsNullOrEmpty(name)) return "unknown";
            name = Regex.Replace(name.Trim(), @"\.(exe|x86_64|x86|app)$", "", RegexOptions.IgnoreCase);
            if (Known.TryGetValue(name, out var slug)) return slug;
            slug = Regex.Replace(name.ToLowerInvariant(), "[^a-z0-9]+", "-").Trim('-');
            return slug.Length == 0 ? "unknown" : (slug.Length > 64 ? slug.Substring(0, 64) : slug);
        }
    }
}
