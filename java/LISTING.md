# Store listings (Modrinth, CurseForge)

The publisher creates the projects under the Chroma Golem team account; then paste these. Slug everywhere: `rainbow-analytics`.

## Minecraft (Modrinth and CurseForge, one project with Fabric and NeoForge files)

**Name:** Rainbow Analytics
**Summary (Modrinth, 256 chars max):** Crash reports for the mods that use it, sent to their authors so they can fix crashes faster. One-time notice, easy off switch, no usernames or accounts. Library: install it when a mod asks for it.
**Categories:** Library, Utility. **Environment:** client and server, both optional for the other side.
**Loaders:** Fabric, NeoForge. **Versions:** 26.1 to 26.4 (Fabric), 26.1.2+ (NeoForge).
**License:** MIT. **Source:** https://github.com/ChromaGolem/rainbow-mods/tree/main/java
**Version numbers:** `0.1.0+fabric`, `0.1.0+neoforge` (authors compile against `maven.modrinth:rainbow-analytics:<that>`).

**Description:**

> Rainbow Analytics is a library mod. You only need it when another mod lists it as a dependency.
>
> Mods that use it send their authors a report when the game crashes or throws an error **and that mod's code is involved**, plus, if you allow it, which of their features get used. Authors see which game, loader and mod versions crash, and which other mods were installed, so conflicts get fixed instead of guessed at.
>
> **What is sent**, only for mods that use Rainbow:
> - the error and its stack trace, when one of those mods is in it (never the rest of the crash report: no world, entity or player details)
> - which features and settings are used (usage stats; can be turned off on its own)
> - Minecraft, loader and mod versions, your mod list (ids and versions), your operating system
> - a random id made for this install
>
> **Never sent:** your username, Minecraft account, worlds, saves, servers you join, or chat. Your name is removed from file paths in stack traces.
>
> **You're in control.** The first time you reach the title screen you get one notice with a "Turn off" button. Everything is also in `config/rainbow-analytics.toml`: crash reports, usage stats, and a per-mod switch. Set `consent = "ask"` to be asked before anything is sent.
>
> Rainbow never updates itself, never downloads code, and does its work off the game thread. It is open source (MIT).
>
> **Mod authors:** two lines to get crash reports from your players. See the guide: https://rainbowanalytics.gg/mods/minecraft

Telemetry disclosure (Modrinth rule 1.11): the description above, the in-game notice and the config file all name what is collected and how to turn it off.

## Hytale (CurseForge)

**Name:** Rainbow Analytics
**Summary:** Crash and error reports for the server plugins that use it, sent to their authors. Console notice, one-line off switch, no player names or accounts. Library: install it when a plugin asks for it.
**Category:** Library.

**Description:**

> Rainbow Analytics is a library plugin for Hytale servers. You only need it when another plugin lists it as a dependency.
>
> Plugins that use it send their authors the errors their code throws on your server (a failing command, event handler or crash) and, if you allow it, which of their features get used, with the server version and your plugin list so conflicts can be found.
>
> **Never sent:** player names, accounts, world data or chat. The server gets a random install id.
>
> On first start it prints a notice in the console. Turn it off in `mods/gg.rainbowanalytics_RainbowAnalytics/rainbow-analytics.toml` (`crash_reports = false`, `usage_stats = false`, or per plugin under `[mods]`). Set `consent = "ask"` to send nothing until you opt in.
>
> Open source (MIT): https://github.com/ChromaGolem/rainbow-mods/tree/main/java

(The Hytale data folder name above is a guess at how Hytale names a plugin's folder; check it on a real server before publishing.)
