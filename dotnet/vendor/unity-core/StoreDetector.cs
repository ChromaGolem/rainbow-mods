using System;

namespace RainbowAnalyticsSDK.Core
{
    /// <summary>What the process can tell about the store client that launched it.</summary>
    internal sealed class StoreLaunch
    {
        /// <summary>"steam" when the Steam client launched the game, otherwise null.</summary>
        public string Store;
        /// <summary>True on a Steam Deck (or another device in Steam's Deck mode).</summary>
        public bool SteamDeck;
        /// <summary>The Steam app id the client launched, or null.</summary>
        public string SteamAppId;
    }

    /// <summary>
    /// Reads the environment variables the Steam client sets for the games it launches. Needs no
    /// Steamworks SDK. Under Proton the variables reach Windows builds too, so a Windows build running
    /// on a Steam Deck is recognised. Engine-free: the caller supplies the environment.
    /// </summary>
    internal static class StoreDetector
    {
        public static StoreLaunch Detect(Func<string, string> environment)
        {
            var launch = new StoreLaunch();
            if (environment == null) return launch;

            string appId = Read(environment, "SteamAppId");
            if (!IsAppId(appId)) appId = Read(environment, "SteamGameId");
            bool deck = Read(environment, "SteamDeck") == "1";

            if (IsAppId(appId) || deck)
            {
                launch.Store = "steam";
                launch.SteamDeck = deck;
                launch.SteamAppId = IsAppId(appId) ? appId : null;
            }
            return launch;
        }

        private static string Read(Func<string, string> environment, string name)
        {
            try { return (environment(name) ?? "").Trim(); }
            catch (Exception) { return ""; }   // some platforms refuse to read the environment
        }

        // An app id is a positive whole number; "0" is what a launch outside Steam can leave behind
        private static bool IsAppId(string value)
        {
            if (string.IsNullOrEmpty(value) || value.Length > 20) return false;
            foreach (char c in value) if (c < '0' || c > '9') return false;
            return value.TrimStart('0').Length > 0;
        }
    }
}
