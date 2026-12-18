using System;
using RainbowAnalytics.Mods;
using StardewModdingAPI;

namespace RainbowAnalytics.Smapi
{
    /// <summary>
    /// What helper.ModRegistry.GetApi&lt;IRainbowAnalyticsApi&gt;("ChromaGolem.RainbowAnalytics") returns:
    /// one instance per asking mod (SMAPI's GetApi(IModInfo)), so every call is already that mod's
    /// and a mod can't send events as another. SMAPI proxies it to the interface the mod copied
    /// (api/IRainbowAnalyticsApi.cs), so the member names and types here are the contract.
    /// </summary>
    public sealed class RainbowApi
    {
        private readonly IModInfo _mod;
        private RainbowMod _handle;

        internal RainbowApi(IModInfo mod) => _mod = mod;

        /// <summary>
        /// The asking mod's own Mod instance: the core tells mods apart by the assembly of what it's
        /// given, and an IModInfo is SMAPI's object, the same assembly for every mod.
        /// </summary>
        private object Target => (object)SmapiHost.ModInstance(_mod) ?? _mod.Manifest.UniqueID;

        public bool Register(string modKey)
        {
            try
            {
                _handle = RainbowMod.Register(Target, modKey);
                return _handle != null;
            }
            catch (Exception)
            {
                return false;
            }
        }

        public bool Active => _handle?.Active ?? false;

        public void Event(string eventId) => Handle.Event(eventId);

        public void Event(string eventId, double value) => Handle.Event(eventId, value);

        public void Error(Exception exception) => Handle.Error(exception);

        public void Error(string message) => Handle.Error(message);

        public void Breadcrumb(string text) => Handle.Breadcrumb(text);

        public void Progression(string status, string progression01, string progression02 = null, string progression03 = null, int score = 0) =>
            Handle.Progression(ParseStatus(status), progression01, progression02, progression03, score == 0 ? (int?)null : score);

        public void SetDimension(int slot, string value) => Handle.SetDimension(slot, value);

        private RainbowMod Handle => _handle ?? RainbowMod.For(Target);

        internal static ProgressionStatus ParseStatus(string status) =>
            (status ?? "").Trim().ToLowerInvariant() switch
            {
                "start" or "started" => ProgressionStatus.Start,
                "fail" or "failed" => ProgressionStatus.Fail,
                _ => ProgressionStatus.Complete,
            };
    }
}
