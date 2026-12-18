# Listing text: Rainbow Analytics on Nexus Mods (Stardew Valley)

Upload `Rainbow Analytics <version>.zip` from `dotnet/smapi/tests/run.sh` (the Nexus build: asks
before sending). Before the first upload, the publisher emails Nexus staff with a link to the source
(Nexus restricts files that send information unless staff approve them). After upload, put the
mod's Nexus id in `manifest.json` `UpdateKeys` (`"Nexus:<id>"`) so SMAPI shows update alerts.

**Name:** Rainbow Analytics
**Category:** Modding Tools
**Summary:** Crash reports for the Stardew mods you use, sent to their authors only if you agree. Does nothing on its own.

**Description:**

Rainbow Analytics lets mod authors find out when their mod breaks on someone's farm.

It does nothing by itself. Some mods use it: when one of those mods hits an error, Rainbow asks
you, in game, whether to send that error to the mod's author. If you say yes, the author gets the
error, your game and SMAPI versions, and your mod list. Errors from mods that don't use Rainbow are
never sent.

[b]Nothing is sent until you agree.[/b] You can answer per error, or choose "Always send".

[b]What is sent:[/b] the error and its stack trace (your Windows/Mac user name is removed from file
paths), your Stardew Valley and SMAPI versions, the list of loaded mods with their versions, and a
random id for this install. Never your name, your Nexus or Steam account, your farm or your saves.

[b]Turning it off:[/b] in Generic Mod Config Menu, in config.json, or type [i]rainbow crashes off[/i]
in the SMAPI console. Uninstalling it is always safe: mods that use it work the same without it.

[b]Open source.[/b] It is not obfuscated, never downloads code and never updates itself.
Source: https://rainbowanalytics.gg/mods/stardew-valley

[b]For mod authors:[/b] add it as an optional dependency and three lines in your Entry. Guide:
https://rainbowanalytics.gg/mods/stardew-valley

**Requirements:** SMAPI 4.0 or later, Stardew Valley 1.6. Optional: Generic Mod Config Menu.
