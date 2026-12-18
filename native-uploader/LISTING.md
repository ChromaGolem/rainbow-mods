# Listing text (Nexus Mods: Skyrim Special Edition, Fallout 4, Cyberpunk 2077)

Upload `RainbowAnalytics-Skyrim-<v>.zip`, `RainbowAnalytics-Fallout4-<v>.zip` and
`RainbowAnalytics-Cyberpunk-<v>.zip` (from the release workflow) to each game's page.

**Name:** Rainbow Analytics

**Category:** Utilities (Skyrim: "Utilities"; Fallout 4: "Utilities"; Cyberpunk: "Modders Resources")

**Requirements:** Skyrim: SKSE64, Crash Logger SSE AE VR. Fallout 4: F4SE, Buffout 4 (or Buffout 4 NG).
Cyberpunk 2077: RED4ext.

**Summary:** Crash reports for mod authors. When a mod that uses Rainbow is part of a crash, its author
finds out what crashed and where, so it gets fixed. Open source; one INI line turns it off.

**Description:**

You're probably here because a mod you use lists Rainbow Analytics as a requirement. Its author uses it
to find out when their mod is part of a crash on players' PCs, so they can fix crashes they could never
reproduce themselves.

- Only mods whose own code or records were part of a crash get a report. Crashes that don't involve a
  mod using Rainbow are never sent anywhere.
- A report has: where the game crashed, game / script extender / mod versions, your mod list, Windows
  version and graphics card, and a random id for this game install. Never your name, accounts, saves,
  files or the crash log itself.
- Before the first report you see one notice saying exactly this, with a Cancel button that turns it off.
- `RainbowAnalytics.ini`: `SendCrashReports=false` turns it off, `AskBeforeSending=true` asks after each crash.
- Everything sent is listed in `%LOCALAPPDATA%\RainbowCrashReporter\sent.log`.
- Nothing runs inside the game: the plugin starts a small helper when the game starts, which waits for
  the game to close and then reads the crash log. No hooks, no game addresses: works on every game
  version. No self-updates, no downloaded code. MIT-licensed source.

**For mod authors:** add one small JSON file to your mod, list Rainbow Analytics as a requirement, and
see your crashes grouped by version and by the other mods they happen with at rainbowanalytics.gg.
Free for one mod.

**Before publishing:** Nexus prohibits files that send data unless they're crucial or approved
by staff. Email Nexus staff (support@nexusmods.com) before the first upload: what it sends (the list
above), that it sends nothing unless a registered mod was part of a crash, the one-time notice and INI
switch, and a link to the source. Upload only after they agree.
