// Copy this file into your Stardew Valley mod to use Rainbow Analytics through SMAPI's mod API,
// without referencing its DLL. Your mod keeps working when Rainbow isn't installed: GetApi returns
// null and you skip it. Change the namespace to your mod's; keep the member names and types.
//
//   private IRainbowAnalyticsApi rainbow;
//
//   public override void Entry(IModHelper helper)
//   {
//       helper.Events.GameLoop.GameLaunched += (_, _) =>
//       {
//           rainbow = helper.ModRegistry.GetApi<IRainbowAnalyticsApi>("ChromaGolem.RainbowAnalytics");
//           rainbow?.Register("rbm_your_mod_key");   // from your mod's page on rainbowanalytics.gg
//       };
//   }
//
//   rainbow?.Event("config:hard_mode");             // later, anywhere
//
// Add Rainbow to your manifest.json as an optional dependency:
//   "Dependencies": [ { "UniqueID": "ChromaGolem.RainbowAnalytics", "IsRequired": false } ]
// Full guide: https://rainbowanalytics.gg/guides/smapi-quick-start

using System;

namespace YourModNamespace
{
    /// <summary>Rainbow Analytics for one Stardew Valley mod (yours). Every call is safe at any time.</summary>
    public interface IRainbowAnalyticsApi
    {
        /// <summary>
        /// Starts Rainbow for your mod with its mod key (rbm_...). Call once, in GameLaunched. From
        /// then on, errors SMAPI logs for your mod, or that have your code in the stack, are sent to
        /// you, if the player allows it. Returns false if the key is malformed.
        /// </summary>
        bool Register(string modKey);

        /// <summary>False when the player turned Rainbow off, or before Register.</summary>
        bool Active { get; }

        /// <summary>Counts something: "config:hard_mode", "machine:placed:keg". Parts split by ':' (up to 5).</summary>
        void Event(string eventId);

        /// <summary>Counts something with a number: Event("fish:caught:size", 34).</summary>
        void Event(string eventId, double value);

        /// <summary>Reports an exception you caught, for your mod, with its stack.</summary>
        void Error(Exception exception);

        /// <summary>Reports a problem that isn't an exception ("Content pack X has no Data/Shops entry").</summary>
        void Error(string message);

        /// <summary>A short note sent with your next error, like "Opened the shop" or "Day 14 started".</summary>
        void Breadcrumb(string text);

        /// <summary>Progress through your content: Progression("complete", "quests", "lost_tools", score: 3). Status is start, complete or fail.</summary>
        void Progression(string status, string progression01, string progression02 = null, string progression03 = null, int score = 0);

        /// <summary>Sets custom dimension 1, 2 or 3 (e.g. "multiplayer"), to split your reports by.</summary>
        void SetDimension(int slot, string value);
    }
}
