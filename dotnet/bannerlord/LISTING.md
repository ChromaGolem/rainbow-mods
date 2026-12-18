# Listing: Rainbow Analytics for Mount & Blade II: Bannerlord

Files: `RainbowAnalytics-Bannerlord-<version>.zip` from the release workflow (or `OUT=dir dotnet/bannerlord/tests/run.sh`).
It holds `Modules/RainbowAnalytics/`, so Vortex and manual installs put it in the game folder.

## Owner steps (Andrew)

1. **Nexus Mods** (nexusmods.com/mountandblade2bannerlord): upload the zip as a new mod under the
   Chroma Golem account, category *Utilities*, with the text below. Link the source
   (github.com/ChromaGolem/rainbow-mods). Nexus asks that files sending data are cleared with staff:
   include Bannerlord in the same email as the other Nexus games (the Skyrim/Fallout 4 crash reporter).
   Put the mod page URL into `content/mods/bannerlord.yml` and flip it live.
2. **Steam Workshop**: Bannerlord uploads go through TaleWorlds' own uploader
   (`bin/Win64_Shipping_Client/TaleWorlds.MountAndBlade.SteamWorkshop.exe` with a `WorkshopCreate.xml`
   pointing at the unzipped `Modules/RainbowAnalytics` folder), on Windows, signed in to Steam. Add a
   preview image (our rainbow mark on dark, no game art). Commit the item id it prints.
3. **NuGet**: authors compile against `RainbowAnalytics.Mods`, already published by `dotnet-publish.yml` once
   `NUGET_API_KEY` exists. Nothing extra for Bannerlord.

## Text

**Title:** Rainbow Analytics

**Summary (Nexus, 350 chars):** Crash reports for the mods you use, sent to their authors. Does nothing on its
own: only modules that use Rainbow send anything, and only crashes that run through their own code.

**Description:**

Rainbow Analytics is a library module. Some modules use it to learn when they crash on players' PCs:
which exception, in which game version, next to which other modules. When one of those modules
crashes, Rainbow sends that crash and your module list to that module's author. Crashes in the game
or in modules that don't use Rainbow are never sent.

What is sent
- The exception and its stack trace, with your Windows user name removed from file paths
- Your Bannerlord version
- Your module list and versions
- Your OS and a random id for this install

Never your name, Steam account, saves or characters.

What you see: one notice on the main menu naming the modules that use it, with a *Turn off* button.

Turning it off: `SendCrashReports=false` in `Documents\Mount and Blade II Bannerlord\Configs\RainbowAnalytics\RainbowAnalytics.ini`,
or type `rainbow.off` in the console (Alt + ~). `rainbow.ask on` makes it ask first instead.

Load order: after Harmony, before the modules that use it. The launcher, BLSE and Vortex sort it for you.

Works with BLSE, ButterLib's Better Exception Window and the Xbox app version of the game. Steam, GOG,
Epic and Xbox.

For mod authors: add the dependency to SubModule.xml and call `RainbowMod.Register(this, "rbm_...")`
in `OnSubModuleLoad`. Guide: https://rainbowanalytics.gg/mods/bannerlord

Open source (MIT), not obfuscated, never downloads code, never updates itself.
