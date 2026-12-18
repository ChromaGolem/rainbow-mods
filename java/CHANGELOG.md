# Changelog

## 0.1.0 (Dec 2026)

- First release of the Java mod core and its library mods: Fabric (Minecraft 26.1+), NeoForge (26.1.2+) and Hytale (beta).
- `RainbowMod.register` / `RainbowMod.of`: design events, named events with fields, progression events, custom dimensions, breadcrumbs, reported errors.
- Automatic crash reports from Minecraft's crash-reports folder and uncaught exceptions, sent only to registered mods whose code is in the stack.
- Notice and ask consent modes, `config/rainbow-analytics.toml` with global and per-mod switches, one-time title-screen notice.
- Disk queue, gzip, mod-key signing, Retry-After pauses, Development data for IDE runs.
