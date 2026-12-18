using System;
using System.Collections.Generic;
using System.IO;
using System.Reflection;
using RainbowAnalytics.KSP;
using RainbowAnalytics.Mods;

// Env: RAINBOW_HOST, RAINBOW_KEY (a mod key, or a game key with RAINBOW_SECRET), RAINBOW_DATA_DIR (the stand-in KSP folder)
string Env(string name, string fallback = null) => Environment.GetEnvironmentVariable(name) ?? fallback;
string root = Env("RAINBOW_DATA_DIR");
string gameData = Path.Combine(root, "GameData");
foreach (var dir in new[] { "Squad", "BetterBurnLog/Plugins", "MechJeb2/Plugins", "RainbowAnalytics/Plugins" })
    Directory.CreateDirectory(Path.Combine(gameData, dir));
File.WriteAllText(Path.Combine(gameData, "BetterBurnLog", "BetterBurnLog.version"), "{\"NAME\":\"Better Burn Log\",\"VERSION\":{\"MAJOR\":1,\"MINOR\":4,\"PATCH\":2,\"BUILD\":0}}");

string pluginData = Path.Combine(gameData, "RainbowAnalytics", "PluginData");
var settings = new KspSettings(pluginData);
var host = new E2EHost(pluginData, settings, gameData);
RainbowModCore.Start(host);
// The mod's KSPAddon registers in Awake (FakeModB stands in for GameData/BetterBurnLog/Plugins/BetterBurnLog.dll)
var mod = RainbowMod.Register(typeof(FakeModB.ModB).Assembly, Env("RAINBOW_KEY"), new RainbowModOptions { Host = Env("RAINBOW_HOST"), SecretKey = Env("RAINBOW_SECRET") });
mod.Breadcrumb("Staged");

// What Unity's log hands the plugin (Application.logMessageReceivedThreaded), and what the addon passes on
void Log(string condition, string stackTrace) =>
    RainbowModCore.ReportLog(condition, stackTrace, GameDataIndex.SourceOf(condition, host.Mods));
// An exception in the mod's part module, in Unity's player stack format
Log("NullReferenceException: ModB broke", "FakeModB.ModB.Boom () (at <00000000000000000000000000000000>:0)\nPart.ModulesOnUpdate () (at <00000000000000000000000000000000>:0)\nPart.Update () (at <00000000000000000000000000000000>:0)\n");
// The mod's own error line, by its log prefix
Log("[BetterBurnLog] Couldn't read burn table C:\\Users\\Jane Doe\\KSP\\GameData\\BetterBurnLog\\burns.cfg", "UnityEngine.Debug:LogError(Object)\n");
// Another mod's and the game's errors: nobody's here, dropped
Log("[MechJeb2] Exception in ComputerModule", "MuMech.MechJebCore.FixedUpdate () (at <00000000000000000000000000000000>:0)\n");
Log("Exception: The game itself broke", "Vessel.Update () (at <00000000000000000000000000000000>:0)\n");

System.Threading.Thread.Sleep(2000);
Console.WriteLine("E2E user_id=" + host.InstallId());
RainbowModCore.Quit();
return 0;

class E2EHost : IRainbowModHost
{
    private readonly KspSettings _settings;
    private readonly string _gameData;
    private List<LoadedMod> _mods;
    public E2EHost(string folder, KspSettings settings, string gameData) { DataFolder = folder; _settings = settings; _gameData = gameData; }
    public string StackKey => "ksp";
    public string HostGame => "kerbal-space-program";
    public string HostGameVersion => "1.12.5";
    public string Loader => "ksp";
    public string LoaderVersion => "1.12.5";
    public string DataFolder { get; }
    public bool IsDevelopment => _settings.Development;
    public RainbowModSettings Settings => _settings.Core;
    public List<LoadedMod> Mods => _mods ??= GameDataIndex.Build(_gameData, new[]
    {
        new KeyValuePair<Assembly, string>(typeof(FakeModB.ModB).Assembly, Path.Combine(_gameData, "BetterBurnLog", "Plugins", "BetterBurnLog.dll")),
    }, HostGameVersion);
    public IReadOnlyList<LoadedMod> LoadedMods() => Mods;
    public LoadedMod ModFor(object mod) => GameDataIndex.Find(Mods, mod);
    public void ShowNotice(string title, string text) => Console.WriteLine("NOTICE " + text);
    public void AskToSend(RainbowAskRequest request, Action<RainbowAskAnswer> answer) => answer(RainbowAskAnswer.No);
    public void Log(RainbowLogLevel level, string text) => Console.WriteLine(level + " " + text);

    public string InstallId()
    {
        var file = Path.Combine(DataFolder, "rainbow-analytics.json");
        var text = File.Exists(file) ? File.ReadAllText(file) : "";
        var match = System.Text.RegularExpressions.Regex.Match(text, "\"install_id\"\\s*:\\s*\"([^\"]+)\"");
        return match.Success ? match.Groups[1].Value : "none";
    }
}
