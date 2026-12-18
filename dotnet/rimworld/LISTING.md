# Listing text: Rainbow Analytics on the Steam Workshop (RimWorld)

Upload the `RainbowAnalytics/` folder after `tests/run.sh` (it fills `1.5/`, `1.6/`, `1.7/Assemblies`).
Add `About/Preview.png` (640x360, our rainbow mark on dark, no game art) and `About/PublishedFileId.txt`
appears after the first upload; commit it. Upload from RimWorld's own uploader (Dev mode > Mods >
Upload) or with `.github/workflows/mods-csharp-release.yml` once `STEAM_CONFIG_VDF` and
`RIMWORLD_WORKSHOP_ID` secrets exist. Then put the Workshop URL in the example's `steamWorkshopUrl`
and on /mods/rimworld.

**Title:** Rainbow Analytics

**Description (Steam BBCode):**

[h1]Rainbow Analytics[/h1]
Crash reports for the mods you use, sent to their authors.

Rainbow Analytics does nothing on its own. Some mods use it to learn when they throw red errors on
players' machines: which error, in which RimWorld version, next to which other mods. When one of
those mods errors, Rainbow sends that error and your mod list to that mod's author. Errors from mods
that don't use Rainbow are never sent.

[h2]What is sent[/h2]
[list]
[*]The error and its stack trace, with your user name removed from file paths
[*]Your RimWorld version
[*]The active mods and their versions
[*]A random id for this install
[/list]
Never your name, Steam account, saves or colony.

[h2]Turning it off[/h2]
Options > Mod settings > Rainbow Analytics. You can also have it ask before each report.

[h2]Load order[/h2]
Anywhere before the mods that use it. RimWorld and RimSort sort it for you.

[h2]For mod authors[/h2]
Add it to modDependencies and loadAfter, reference RainbowAnalytics.Mods.dll (Private=false), and
call [b]RainbowMod.Register(this, "rbm_...")[/b] in your Mod constructor.
Guide: https://rainbowanalytics.gg/mods/rimworld

Open source, not obfuscated, never downloads code, never updates itself.
