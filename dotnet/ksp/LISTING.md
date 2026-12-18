# Listing: Rainbow Analytics for Kerbal Space Program

Files: `RainbowAnalytics-KSP-<version>.zip` (holds `GameData/RainbowAnalytics/`), attached by the release
workflow to the GitHub release `ksp-v<version>` in ChromaGolem/rainbow-mods.

## Owner steps (Andrew)

1. **CKAN**: open a pull request to KSP-CKAN/NetKAN adding `NetKAN/RainbowAnalytics.netkan` (copy of
   `dotnet/ksp/RainbowAnalytics.netkan`) once the first `ksp-v` release exists. CKAN's bot then indexes
   each new release by itself.
2. **SpaceDock** (spacedock.info): create the mod under the Chroma Golem account, game KSP 1.12.5,
   license MIT, source link github.com/ChromaGolem/rainbow-mods, upload the zip, paste the text below.
3. **KSP Forum**, Add-on Releases: post a thread with the text below. The forum's add-on rules need the
   license named in the post, a link to the source, and every download location to say clearly what the
   mod sends (rule 7); the in-game switch at the Space Center covers rule 8. Keep the "What is sent"
   section in every location.
4. Put the forum or SpaceDock URL into `content/mods/kerbal-space-program.yml` (rainbow-analytics) and flip it live.

## Text

**Title:** [1.12.x] Rainbow Analytics: crash reports for the mods you use, sent to their authors

**License:** MIT. **Source:** https://github.com/ChromaGolem/rainbow-mods (dotnet/ksp)

Rainbow Analytics is a library plugin. Some mods use it to learn when they throw exceptions in
players' games: which exception, in which KSP version, next to which other mods. When one of those
mods throws, Rainbow sends that error and your GameData folder list to that mod's author. Errors in
stock KSP or in mods that don't use Rainbow are never sent. On its own, with no mod using it, it does
nothing at all.

**What is sent** (over HTTPS to rainbowanalytics.gg)
- The exception and its stack trace, with your user name removed from file paths
- Your KSP version
- The folders in your GameData and their versions
- Your OS and a random id for this install

Never your name, saves, craft or Steam account. Nothing is sent about mods that don't use Rainbow.

**What you see:** once loading finishes, a notice naming the mods that use it, with *OK* and *Turn off*.

**Turning it off:** the Rainbow Analytics button on the Space Center toolbar (*Turn off*, or *Ask first*
to approve each report), or `sendCrashReports = False` in `GameData/RainbowAnalytics/PluginData/RainbowAnalytics.cfg`.

**Install:** CKAN, or copy `GameData/RainbowAnalytics` into your GameData.

**For mod authors:** reference `RainbowAnalytics.Mods.dll` (Private=false), depend on RainbowAnalytics in
your netkan, and call `RainbowMod.Register(this, "rbm_...")` in your addon's Awake.
Guide: https://rainbowanalytics.gg/mods/kerbal-space-program

Not obfuscated, never downloads code, never updates itself.
