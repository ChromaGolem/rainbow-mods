# Rainbow Analytics

**This library does nothing on its own.** It's here because a mod you installed depends on it to send
its author error reports.

When a mod that uses Rainbow Analytics throws an error, and only when the error runs through that mod's
own code, the library sends the author:

- the error and its stack trace (your user name is removed from file paths),
- the game, loader and mod versions,
- the list of mods you have loaded,
- your operating system,
- a random install id, made on your PC and shared by every Rainbow mod in this game.

No names, Steam ids, save files or IP-based location. Mods may also send anonymous usage events (which
settings were chosen, which features were used). The first launch shows a notice naming the mods.

## Turning it off

- **BepInEx**: in `BepInEx/config/gg.rainbowanalytics.cfg` (or your mod manager's config editor), under
  `[Error reports]`, set `Enabled = false`. `UsageEvents = false` keeps error reports but stops usage events.
  `Mode = Ask` sends nothing until you say yes to a report.
- **MelonLoader**: in `UserData/MelonPreferences.cfg`, under `[RainbowAnalytics]`, set `ErrorReports = false`
  (or `UsageEvents = false`).

The source is open: https://github.com/ChromaGolem/rainbow-mods/tree/main/dotnet. It never
updates itself or downloads code, and it never blocks the game: everything is sent from a background thread.

## For mod authors

Add this package as a dependency, reference `RainbowAnalytics.Mods.dll` (NuGet `RainbowAnalytics.Mods`,
compile-only: don't ship it), and register when your mod loads:

```csharp
[BepInDependency("gg.rainbowanalytics")]
public class Plugin : BaseUnityPlugin
{
    internal static RainbowMod rainbow;

    private void Awake()
    {
        rainbow = RainbowMod.Register(this, "rbm_your_mod_key");
        rainbow.Event("config:hard_mode", HardMode.Value ? 1 : 0);
    }
}
```

Your mod key is in your mod's settings on https://rainbowanalytics.gg. It can only send, so it's safe to ship.
