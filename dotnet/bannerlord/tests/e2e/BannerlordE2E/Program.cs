using System;
using System.Collections.Generic;
using System.Runtime.CompilerServices;
using RainbowAnalytics.Bannerlord;
using RainbowAnalytics.Mods;

// Env: RAINBOW_HOST, RAINBOW_KEY (a mod key, or a game key with RAINBOW_SECRET), RAINBOW_DATA_DIR,
// RAINBOW_CRASH (mod|game): whose code the crash runs through. Like the game, the process ends right
// after the crash: whatever reached the collector was sent by the crash hook itself.
string Env(string name, string fallback = null) => Environment.GetEnvironmentVariable(name) ?? fallback;
_ = typeof(HarmonyLib.Harmony).Assembly;   // Bannerlord.Harmony loads Harmony before Rainbow

var settings = new BannerlordSettings(Env("RAINBOW_DATA_DIR"));
var host = new E2EHost(Env("RAINBOW_DATA_DIR"), settings);
RainbowModCore.Start(host);
CrashHooks.OnException = CrashHooks.ReportCrash;
var targets = CrashHooks.FindEntryPoints(new[] { new[] { typeof(Engine).FullName + ", " + typeof(Engine).Assembly.GetName().Name, "ApplicationTick" } });
int watched = CrashHooks.Install(targets, Console.WriteLine);

// A module registers in OnSubModuleLoad, by its assembly here (FakeModB stands in for the module's dll)
var mod = RainbowMod.Register(typeof(FakeModB.ModB).Assembly, Env("RAINBOW_KEY"), new RainbowModOptions { Host = Env("RAINBOW_HOST"), SecretKey = Env("RAINBOW_SECRET") });
mod.Breadcrumb("Entered a siege");
Engine.ApplicationTick(0.016f, () => { });   // a normal tick
System.Threading.Thread.Sleep(1500);         // the core thread starts the session
Console.WriteLine("E2E user_id=" + host.InstallId() + " watched=" + watched);
try
{
    Engine.ApplicationTick(0.016f, Env("RAINBOW_CRASH", "mod") == "game" ? FakeGame.World.Crash : FakeModB.ModB.Boom);
}
catch (Exception e)
{
    Console.WriteLine("E2E crashed: " + e.GetType().Name);
    Environment.Exit(3);   // the game's crash window, then the process is gone
}
Console.WriteLine("E2E no crash?");
return 1;

/// <summary>Stands in for TaleWorlds.DotNet.Managed: the engine's tick into C#, running module code.</summary>
public static class Engine
{
    [MethodImpl(MethodImplOptions.NoInlining)]
    public static void ApplicationTick(float dt, Action modules) => modules();
}

class E2EHost : IRainbowModHost
{
    private readonly BannerlordSettings _settings;
    public E2EHost(string folder, BannerlordSettings settings) { DataFolder = folder; _settings = settings; }
    public string StackKey => "bannerlord";
    public string HostGame => "bannerlord";
    public string HostGameVersion => ModuleIndex.CleanVersion("v1.2.12.77991");
    public string Loader => "bannerlord";
    public string LoaderVersion => HostGameVersion;
    public string DataFolder { get; }
    public bool IsDevelopment => _settings.Development;
    public RainbowModSettings Settings => _settings.Core;

    private List<LoadedMod> _mods;
    public IReadOnlyList<LoadedMod> LoadedMods() => _mods ??= ModuleIndex.Build(new[]
    {
        new ModuleEntry { Id = "Native", Name = "Native", Version = "v1.2.12.0", IsOfficial = true },
        new ModuleEntry { Id = "Bannerlord.Harmony", Name = "Harmony", Version = "v2.3.3.207", DllNames = { "Bannerlord.Harmony.dll" } },
        new ModuleEntry { Id = "BetterSieges", Name = "Better Sieges", Version = "v2.0.1.0", DllNames = { "FakeModB.dll" } },
    }, AppDomain.CurrentDomain.GetAssemblies());
    public LoadedMod ModFor(object mod) => ModuleIndex.Find((List<LoadedMod>)LoadedMods(), mod);
    public void ShowNotice(string title, string text) => Console.WriteLine("NOTICE " + text);
    public void AskToSend(RainbowAskRequest request, Action<RainbowAskAnswer> answer) => answer(RainbowAskAnswer.No);
    public void Log(RainbowLogLevel level, string text) => Console.WriteLine(level + " " + text);

    public string InstallId()
    {
        var file = System.IO.Path.Combine(DataFolder, "rainbow-analytics.json");
        var text = System.IO.File.Exists(file) ? System.IO.File.ReadAllText(file) : "";
        var match = System.Text.RegularExpressions.Regex.Match(text, "\"install_id\"\\s*:\\s*\"([^\"]+)\"");
        return match.Success ? match.Groups[1].Value : "none";
    }
}
