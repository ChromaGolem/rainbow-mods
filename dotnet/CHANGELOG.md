# Changelog

## 0.1.0

- First release of the C# mod libraries: the shared core (`RainbowAnalytics.Mods`) and library mods for
  BepInEx 5, BepInEx 6 (IL2CPP) and MelonLoader 0.6.1+.
- `RainbowMod.Register(this, "rbm_...")`, then `Event`, `Progression`, `Error`, `Breadcrumb`, `SetDimension`.
- Errors are sent to a mod only when its code is in them: a stack frame in its assembly, a Harmony patch it
  owns on a method in the stack, or a line it logged itself. Everything else stays on the player's PC.
- Every event carries the game version, loader version and a modpack hash; session starts carry the mod list.
- One notice per install (BepInEx 5 shows it in game), an off switch in the loader's config, and an ask
  mode for sites that require it.
- Mount & Blade II: Bannerlord module (`Modules/RainbowAnalytics`, game 1.2.12 to 1.5.x, Steam/GOG/Epic and Xbox):
  crashes seen by Harmony finalizers on the engine's entry points, ini + console off switch (`rainbow.off`).
- Kerbal Space Program 1.12 plugin (`GameData/RainbowAnalytics`, net472 core): exceptions from Unity's log,
  GameData folders as the mod list, Space Center toolbar off switch, CKAN netkan.
