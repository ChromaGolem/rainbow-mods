using System.Linq;
using RainbowAnalytics.Mods;
using Terraria.Localization;
using Terraria.ModLoader;
using Terraria.ModLoader.Config;

namespace RainbowAnalytics
{
    /// <summary>
    /// /rainbow in chat (and "rainbow" in a dedicated server's console): shows what's on, changes it,
    /// and answers "send this report?" in ask mode.
    /// </summary>
    public sealed class RainbowCommand : ModCommand
    {
        public override CommandType Type => CommandType.Chat | CommandType.Console;
        public override string Command => "rainbow";
        public override string Usage => Language.GetTextValue("Mods.RainbowAnalytics.Commands.Rainbow.Usage");
        public override string Description => Language.GetTextValue("Mods.RainbowAnalytics.Commands.Rainbow.Description");

        public override void Action(CommandCaller caller, string input, string[] args)
        {
            var config = ModContent.GetInstance<RainbowConfig>();
            string Text(string key, params object[] format) => Mod.GetLocalization(key).Format(format);
            string OnOff(bool value) => Text(value ? "On" : "Off");

            string first = args.Length > 0 ? args[0].ToLowerInvariant() : "";
            string second = args.Length > 1 ? args[1].ToLowerInvariant() : "";
            switch (first)
            {
                case "yes":
                case "no":
                case "always":
                    var answer = first == "yes" ? RainbowAskAnswer.Yes : first == "always" ? RainbowAskAnswer.Always : RainbowAskAnswer.No;
                    if (!RainbowSystem.Answer(answer))
                        caller.Reply(Text("NothingToAnswer"));
                    return;
                case "on":
                case "off":
                    config.CrashReports = first == "on";
                    Save(config, caller, Text("Saved"));
                    return;
                case "usage" when second == "on" || second == "off":
                    config.UsageEvents = second == "on";
                    Save(config, caller, Text("Saved"));
                    return;
                case "ask" when second == "on" || second == "off":
                    config.AskBeforeSending = second == "on";
                    Save(config, caller, Text("Saved"));
                    return;
                case "":
                    string mods = string.Join(", ", RainbowModCore.RegisteredMods);
                    caller.Reply(Text("Status", OnOff(config.CrashReports), OnOff(config.UsageEvents), OnOff(config.AskBeforeSending),
                        mods.Length > 0 ? mods : Text("None")));
                    return;
                default:
                    caller.Reply(Usage);
                    return;
            }
        }

        private static void Save(RainbowConfig config, CommandCaller caller, string saved)
        {
            config.SaveChanges();
            config.OnChanged();
            caller.Reply(saved);
        }
    }
}
