# Store listings: Rainbow Analytics for The Sims 4

Ready to paste once the store accounts exist. Nothing here has been published. Build the files with
`python3 python/tools/build.py --python <python3.7>` (or take them from the `mods-python-v*` GitHub
release): `RainbowAnalytics_<version>_CurseForge.zip` and `RainbowAnalytics_<version>_Nexus.zip`.

Rules checked (Dec 18, 2026):
- CurseForge's Sims 4 moderation guidelines (Maxis): no software that "damages, interferes with or
  disrupts another's network" (spyware is named), mods must be free with no paid features, and must
  follow EA's mod policy. Nothing specific on telemetry; we disclose everything up front anyway.
- EA's Sims 4 mod policy: free and non-commercial, no in-mod payment features or ads, and **no EA
  trademarks** (no Plumbob, Sims logo or "The Sims" styling) in the name, art or promotion. The
  name is "Rainbow Analytics for The Sims 4"; "for The Sims 4" only says what it works with.
- Sims players are wary of "tracker" mods (Privacy Protector exists because some mods phoned home
  in secret). Lead with what is sent, how to turn it off, and the source link.

## CurseForge (main venue): project "Rainbow Analytics"

Game: The Sims 4. Class: Mods. Category: Script Mods (also Utilities if offered). License: MIT.
Main file: `RainbowAnalytics_<version>_CurseForge.zip`. Source: link to
https://github.com/ChromaGolem/rainbow-mods/tree/main/python. Logo: our rainbow mark, no Sims art.
Mod authors then add it to their own projects as a **Required Dependency**.

Summary (one line):
> Error reports for script mod authors. Mods that use it send the errors they cause to their own
> authors, so bugs get fixed. Sends nothing on its own.

Description:
> **Rainbow Analytics is a library mod.** Other mods use it to find out when they break in your game,
> so their authors can fix it without waiting for someone to post a lastException file. If a mod you
> downloaded lists Rainbow Analytics as a requirement, install this too. On its own it does nothing.
>
> **What you'll see:** the first time a lot loads, one notice names the mods that use it, with a
> **Turn off** button. After that it works in the background.
>
> **What's sent**, only for mods that use it, and only for errors their own code causes:
> - the error and its traceback (the same thing that goes in lastException.txt)
> - the game version and your installed packs (EP/GP/SP codes)
> - the names of your other script mods, to spot conflicts
> - your operating system and a random id made for this install
>
> **Never sent:** your EA account or name, your Sims, households or saves, your custom content, or
> anything about errors other mods cause.
>
> **Turn it off any time:** type `rainbow.off` in the cheat console (Ctrl+Shift+C), or open
> `Documents/Electronic Arts/The Sims 4/mod_data/rainbow_analytics/settings.cfg` and set
> `crash_reports = off`. `rainbow.status` shows what it's doing.
>
> **Safe by design:** it never downloads or runs code, never updates itself, isn't obfuscated, and
> the full source is public (MIT). It doesn't slow the game down: reports are sent from a background
> thread a few at a time.
>
> Works with Better Exceptions, MC Command Center and the Sims 4 Community Library. Install:
> put the `RainbowAnalytics` folder in your Mods folder and allow script mods in Game Options > Other.
>
> **Mod authors:** two lines of Python and you get every error your mod causes, grouped, with the
> game version and packs. https://rainbowanalytics.gg/mods/the-sims-4

## Nexus Mods (The Sims 4): "Rainbow Analytics for The Sims 4"

Nexus restricts files that send information unless it's crucial or staff approve. Before
uploading, email Nexus staff with the source link and this summary: the Nexus file asks before
sending anything (it is built with `distribution.txt` set to ask), only for mods that register
with it, only their own errors; it never downloads code and isn't obfuscated. Upload
`RainbowAnalytics_<version>_Nexus.zip` as the main file. Category: Utilities.

Summary:
> Error reports for script mod authors, only if you say yes. Mods that use it can send the errors
> they cause to their own authors.

Description: as CurseForge, but replace "What you'll see" with:
> **Nothing is sent until you agree.** The first time a lot loads, it asks whether to send error
> reports to the authors of the mods that use it. You can change your answer any time with
> `rainbow.on` / `rainbow.off` in the cheat console.

## Others

Mod The Sims and Tumblr/Patreon-hosted mods: authors can link the CurseForge page as the
requirement. Don't upload copies elsewhere, so there is one place to get updates.

## Before the first upload

Run the in-game checklist at the end of README.md on Windows and Mac. The CurseForge page must not
go up before that, because the Sims community will judge the first version it sees.
