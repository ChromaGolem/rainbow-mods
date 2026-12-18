using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using System.Threading;
using HarmonyLib;
using RainbowAnalytics.Mods;

// Env: RAINBOW_HOST, RAINBOW_KEY_A/_B (mod keys, or game keys with RAINBOW_SECRET_A/_B), RAINBOW_DATA_DIR, RAINBOW_MODE (notice|ask|off)
string Env(string name, string fallback = null) => Environment.GetEnvironmentVariable(name) ?? fallback;
var host = new E2EHost(Env("RAINBOW_DATA_DIR"), Env("RAINBOW_MODE", "notice"));
var harmony = new Harmony("e2e.moda");
harmony.Patch(AccessTools.Method(typeof(FakeGame.World), nameof(FakeGame.World.Update)),
              postfix: new HarmonyMethod(typeof(ModA), nameof(ModA.UpdatePostfix)));

// The library mod starts first; mods register as they load
RainbowModCore.Start(host);
var a = RainbowMod.Register(new ModA(), Env("RAINBOW_KEY_A"), new RainbowModOptions { Host = Env("RAINBOW_HOST"), SecretKey = Env("RAINBOW_SECRET_A") });
var b = RainbowMod.Register(typeof(FakeModB.ModB).Assembly, Env("RAINBOW_KEY_B"), new RainbowModOptions { Host = Env("RAINBOW_HOST"), SecretKey = Env("RAINBOW_SECRET_B") });

a.SetDimension(1, "co-op");
a.Event("config:hard_mode", 1);
a.Progression(ProgressionStatus.Complete, "moon", "titan", score: 3);
b.Breadcrumb("Opened the shop");

// Mod B's own exception, caught by "game" code the way a loader catches a plugin's
RainbowModCore.ReportException(FakeGame.World.Catch(FakeModB.ModB.Boom), "Mod B");
// The game's own error: nobody's, dropped
RainbowModCore.ReportException(FakeGame.World.Catch(FakeGame.World.Crash));
// Unity's log line for an exception inside the game method Mod A patches
RainbowModCore.ReportLog("NullReferenceException: Object reference not set to an instance of an object",
                         "(wrapper dynamic-method) FakeGame.World.DMD<FakeGame.World::Update>()\nFakeGame.World.Call (System.Action callback) [0x00000] in <0>:0");
// A path with the player's name in it
a.Error(@"Couldn't read C:\Users\Jane Doe\AppData\LocalLow\Game\moda.json");

if (host.Mode == RainbowConsentMode.Ask)
{
    // The player answers Yes after a moment
    Thread.Sleep(500);
    host.AnswerAll(RainbowAskAnswer.Yes);
}
// Long enough for the one-time notice (it waits 5 seconds so it can name every mod that registers while loading)
Thread.Sleep(host.Mode == RainbowConsentMode.Ask ? 1500 : 6000);
Console.WriteLine("E2E user_id=" + host.InstallId() + " notices=" + host.Notices + " asks=" + host.Asks);
RainbowModCore.Quit();

class ModA
{
    public static void UpdatePostfix(ref int __result) => __result++;
}

class E2EHost : IRainbowModHost
{
    private readonly string _folder;
    private readonly RainbowModSettings _settings = new RainbowModSettings();
    private readonly List<Action<RainbowAskAnswer>> _pending = new List<Action<RainbowAskAnswer>>();
    public int Notices, Asks;

    public E2EHost(string folder, string mode)
    {
        _folder = folder;
        _settings.Mode = mode == "ask" ? RainbowConsentMode.Ask : RainbowConsentMode.Notice;
        _settings.CrashReports = mode != "off";
    }

    public RainbowConsentMode Mode => _settings.Mode;
    public string StackKey => "bepinex";
    public string HostGame => HostGames.SlugFor("Lethal Company");
    public string HostGameVersion => "v80";
    public string Loader => "bepinex";
    public string LoaderVersion => "5.4.23.2";
    public string DataFolder => _folder;
    public bool IsDevelopment => false;
    public RainbowModSettings Settings => _settings;

    public IReadOnlyList<LoadedMod> LoadedMods() => new List<LoadedMod>
    {
        new LoadedMod { Id = "e2e.moda", Name = "E2E Mod A", Version = "3.2.1", Assemblies = { typeof(ModA).Assembly }, HarmonyIds = { "e2e.moda" }, LogSource = "E2E Mod A" },
        new LoadedMod { Id = "e2e.modb", Name = "E2E Mod B", Version = "2.0.1", Assemblies = { typeof(FakeModB.ModB).Assembly }, LogSource = "Mod B" },
        new LoadedMod { Id = "evaisa.lethallib", Name = "LethalLib", Version = "0.16.2" },
    };

    public LoadedMod ModFor(object mod)
    {
        var assembly = mod as Assembly ?? mod.GetType().Assembly;
        return LoadedMods().FirstOrDefault(m => m.Assemblies.Contains(assembly));
    }

    public void ShowNotice(string title, string text) { Notices++; Console.WriteLine("NOTICE " + text); }

    public void AskToSend(RainbowAskRequest request, Action<RainbowAskAnswer> answer)
    {
        Asks++;
        Console.WriteLine("ASK " + request.Question);
        lock (_pending) _pending.Add(answer);
    }

    public void AnswerAll(RainbowAskAnswer answer)
    {
        List<Action<RainbowAskAnswer>> pending;
        lock (_pending) { pending = _pending.ToList(); _pending.Clear(); }
        foreach (var callback in pending) callback(answer);
    }

    public void Log(RainbowLogLevel level, string text) => Console.WriteLine(level + " " + text);

    public string InstallId()
    {
        var file = System.IO.Path.Combine(_folder, "rainbow-analytics.json");
        var text = System.IO.File.Exists(file) ? System.IO.File.ReadAllText(file) : "";
        var match = System.Text.RegularExpressions.Regex.Match(text, "\"install_id\"\\s*:\\s*\"([^\"]+)\"");
        return match.Success ? match.Groups[1].Value : "none";
    }
}
