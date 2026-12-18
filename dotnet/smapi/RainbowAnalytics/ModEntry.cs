using System;
using System.Linq;
using HarmonyLib;
using RainbowAnalytics.Mods;
using StardewModdingAPI;
using StardewModdingAPI.Events;

namespace RainbowAnalytics.Smapi
{
    /// <summary>
    /// The Rainbow Analytics SMAPI mod. On its own it sends nothing: it waits for other mods to
    /// register with their mod keys, then reports their errors (and any usage counts they send) to
    /// their authors, as the player's config allows.
    /// </summary>
    public sealed class ModEntry : Mod
    {
        private ModConfig _config;
        private readonly RainbowModSettings _settings = new RainbowModSettings();
        private StardewUi _ui;
        private int _modCount;

        public override void Entry(IModHelper helper)
        {
            _config = helper.ReadConfig<ModConfig>();
            ApplyConfig();
            _ui = new StardewUi(Monitor, helper.Translation);

            try
            {
                RainbowModCore.Start(new SmapiHost(helper, Monitor, _ui, _settings));
            }
            catch (Exception ex)
            {
                Monitor.Log($"Rainbow Analytics couldn't start and will stay off: {ex.GetBaseException().Message}", LogLevel.Warn);
                return;
            }
            MonitorPatch.Apply(new Harmony(ModManifest.UniqueID), Monitor);

            helper.Events.GameLoop.GameLaunched += OnGameLaunched;
            helper.Events.GameLoop.UpdateTicked += OnUpdateTicked;
            helper.ConsoleCommands.Add("rainbow", helper.Translation.Get("command.help"), OnCommand);
            AppDomain.CurrentDomain.ProcessExit += (_, _) => RainbowModCore.Quit();
        }

        /// <summary>One instance per asking mod, so calls are always that mod's own.</summary>
        public override object GetApi(IModInfo mod) => new RainbowApi(mod);

        private void ApplyConfig()
        {
            _settings.CrashReports = _config.CrashReports;
            _settings.UsageEvents = _config.UsageEvents;
            _settings.Mode = _config.AskBeforeSending ? RainbowConsentMode.Ask : RainbowConsentMode.Notice;
        }

        private void SaveConfig()
        {
            Helper.WriteConfig(_config);
            ApplyConfig();
        }

        private void OnGameLaunched(object sender, GameLaunchedEventArgs e)
        {
            _modCount = Helper.ModRegistry.GetAll().Count();
            RainbowModCore.ModListChanged();
            RegisterConfigMenu();
        }

        private void OnUpdateTicked(object sender, UpdateTickedEventArgs e)
        {
            _ui.Tick();
            // Mods can't be added while the game runs, but SMAPI's ModRegistry is the source of
            // truth; checking once a minute is free and catches anything unusual.
            if (e.IsMultipleOf(3600))
            {
                int count = Helper.ModRegistry.GetAll().Count();
                if (count != _modCount)
                {
                    _modCount = count;
                    RainbowModCore.ModListChanged();
                }
            }
        }

        private void RegisterConfigMenu()
        {
            var gmcm = Helper.ModRegistry.GetApi<IGenericModConfigMenuApi>("spacechase0.GenericModConfigMenu");
            if (gmcm == null)
                return;
            var i18n = Helper.Translation;
            gmcm.Register(ModManifest, reset: () => _config = new ModConfig(), save: SaveConfig);
            gmcm.AddSectionTitle(ModManifest, () => i18n.Get("config.title"));
            gmcm.AddParagraph(ModManifest, () => i18n.Get("config.intro"));
            gmcm.AddBoolOption(ModManifest, () => _config.CrashReports, v => _config.CrashReports = v,
                () => i18n.Get("config.crash-reports.name"), () => i18n.Get("config.crash-reports.tooltip"));
            gmcm.AddBoolOption(ModManifest, () => _config.UsageEvents, v => _config.UsageEvents = v,
                () => i18n.Get("config.usage-events.name"), () => i18n.Get("config.usage-events.tooltip"));
            gmcm.AddBoolOption(ModManifest, () => _config.AskBeforeSending, v => _config.AskBeforeSending = v,
                () => i18n.Get("config.ask.name"), () => i18n.Get("config.ask.tooltip"));
        }

        /// <summary>"rainbow", "rainbow crashes off", "rainbow usage on", "rainbow ask on".</summary>
        private void OnCommand(string name, string[] args)
        {
            var i18n = Helper.Translation;
            string OnOff(bool value) => i18n.Get(value ? "on" : "off");

            if (args.Length >= 2 && (args[1] == "on" || args[1] == "off"))
            {
                bool value = args[1] == "on";
                string setting;
                switch (args[0].ToLowerInvariant())
                {
                    case "crashes": _config.CrashReports = value; setting = i18n.Get("config.crash-reports.name"); break;
                    case "usage": _config.UsageEvents = value; setting = i18n.Get("config.usage-events.name"); break;
                    case "ask": _config.AskBeforeSending = value; setting = i18n.Get("config.ask.name"); break;
                    default: Monitor.Log(i18n.Get("command.help"), LogLevel.Info); return;
                }
                SaveConfig();
                Monitor.Log(i18n.Get("command.saved", new { setting, value = OnOff(value) }), LogLevel.Info);
                return;
            }
            if (args.Length > 0)
            {
                Monitor.Log(i18n.Get("command.help"), LogLevel.Info);
                return;
            }

            string mods = string.Join(", ", RainbowModCore.RegisteredMods);
            Monitor.Log(i18n.Get("command.status", new
            {
                crashes = OnOff(_config.CrashReports),
                usage = OnOff(_config.UsageEvents),
                ask = OnOff(_config.AskBeforeSending),
                mods = mods.Length > 0 ? mods : (string)i18n.Get("command.none"),
            }), LogLevel.Info);
        }
    }
}
