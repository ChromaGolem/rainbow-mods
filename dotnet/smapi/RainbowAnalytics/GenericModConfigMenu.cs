using System;
using StardewModdingAPI;

namespace RainbowAnalytics.Smapi
{
    /// <summary>
    /// The part of Generic Mod Config Menu's API this mod uses (spacechase0.GenericModConfigMenu),
    /// copied as its docs ask. When GMCM is installed, Rainbow's switches appear in its menu; when it
    /// isn't, config.json and the "rainbow" console command still work.
    /// </summary>
    public interface IGenericModConfigMenuApi
    {
        void Register(IManifest mod, Action reset, Action save, bool titleScreenOnly = false);
        void AddSectionTitle(IManifest mod, Func<string> text, Func<string> tooltip = null);
        void AddParagraph(IManifest mod, Func<string> text);
        void AddBoolOption(IManifest mod, Func<bool> getValue, Action<bool> setValue, Func<string> name, Func<string> tooltip = null, string fieldId = null);
    }
}
