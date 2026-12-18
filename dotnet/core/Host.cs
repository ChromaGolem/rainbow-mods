using System;
using System.Collections.Generic;
using System.Reflection;

namespace RainbowAnalytics.Mods
{
    /// <summary>
    /// What a mod loader adapter tells the core about the game, the loader and the player's settings.
    /// One adapter per loader (BepInEx, MelonLoader, SMAPI, RimWorld, tModLoader) implements it in its
    /// shared library mod and calls <see cref="RainbowModCore.Start"/> once. Mod authors never see it.
    /// </summary>
    public interface IRainbowModHost
    {
        /// <summary>The library's stack key, sent as sdk_version "rainbow-&lt;key&gt; 0.1.0": bepinex, melonloader, smapi, rimworld, tmodloader.</summary>
        string StackKey { get; }

        /// <summary>The host game as a slug, the same as its /mods page: "lethal-company", "schedule-i".</summary>
        string HostGame { get; }

        /// <summary>The game's own version, as the game shows it. Empty when the game doesn't say.</summary>
        string HostGameVersion { get; }

        /// <summary>The loader: "bepinex", "melonloader", "smapi", ...</summary>
        string Loader { get; }

        string LoaderVersion { get; }

        /// <summary>A folder for the install id, unsent events and the notice/consent state (inside the loader's own folders).</summary>
        string DataFolder { get; }

        /// <summary>True on a mod author's own machine (a debug run, the loader's dev mode): events go to Development data.</summary>
        bool IsDevelopment { get; }

        /// <summary>Every loaded mod, Rainbow or not. Asked again after <see cref="RainbowModCore.ModListChanged"/>.</summary>
        IReadOnlyList<LoadedMod> LoadedMods();

        /// <summary>The mod that the object a mod passed to <see cref="RainbowMod.Register(object, string)"/> belongs to (its plugin, melon, Mod or Assembly), or null.</summary>
        LoadedMod ModFor(object mod);

        /// <summary>The player's switches, kept in the loader's own config file. Read again whenever the core needs them.</summary>
        RainbowModSettings Settings { get; }

        /// <summary>Shows the one-time notice in notice mode: in game where the loader can, else in its log/console.</summary>
        void ShowNotice(string title, string text);

        /// <summary>
        /// Ask mode: asks the player whether to send an error report. Call <paramref name="answer"/> once,
        /// from any thread, whenever the player answers (or with No when the loader can't ask).
        /// </summary>
        void AskToSend(RainbowAskRequest request, Action<RainbowAskAnswer> answer);

        void Log(RainbowLogLevel level, string text);
    }

    /// <summary>A mod the loader loaded.</summary>
    public sealed class LoadedMod
    {
        /// <summary>Its public id on the loader (BepInEx GUID, melon name, SMAPI UniqueID, packageId...). Sent in the mod list.</summary>
        public string Id;

        /// <summary>Its display name.</summary>
        public string Name;

        public string Version;

        /// <summary>The assemblies that are this mod's code, for attributing errors.</summary>
        public IList<Assembly> Assemblies = new List<Assembly>();

        /// <summary>Harmony ids this mod patches under (beside any patch whose method is in its assemblies).</summary>
        public IList<string> HarmonyIds = new List<string>();

        /// <summary>The name its log lines carry in the loader's log (BepInEx source, melon name), for errors it logs itself.</summary>
        public string LogSource;

        public override string ToString() => (Name ?? Id) + " " + Version;
    }

    public enum RainbowConsentMode
    {
        /// <summary>Error reports are on, with a one-time notice and an off switch in the loader's config.</summary>
        Notice,
        /// <summary>Nothing is sent until the player says yes; each error asks first.</summary>
        Ask,
    }

    /// <summary>The player's switches. Adapters bind these to the loader's config file.</summary>
    public sealed class RainbowModSettings
    {
        /// <summary>Error reports (and the sessions that give their crash-free rate). The one-line off switch.</summary>
        public bool CrashReports = true;

        /// <summary>The mods' own usage events (Event, Progression). Off when CrashReports is off.</summary>
        public bool UsageEvents = true;

        public RainbowConsentMode Mode = RainbowConsentMode.Notice;
    }

    /// <summary>What ask mode shows the player before an error report is sent.</summary>
    public sealed class RainbowAskRequest
    {
        /// <summary>The mods the report would go to, by name.</summary>
        public IList<string> ModNames = new List<string>();

        /// <summary>The error's first line.</summary>
        public string Summary;

        /// <summary>The question, ready to show: "Send this error report to the author of More Company?".</summary>
        public string Question;

        /// <summary>What a report contains, ready to show.</summary>
        public string Details;
    }

    public enum RainbowAskAnswer
    {
        No,
        /// <summary>Send this report (and others this session).</summary>
        Yes,
        /// <summary>Send this and every later report, and usage events, without asking again.</summary>
        Always,
    }

    public enum RainbowLogLevel { Info, Warning, Error }

    /// <summary>A progression event's status.</summary>
    public enum ProgressionStatus { Start, Complete, Fail }
}
