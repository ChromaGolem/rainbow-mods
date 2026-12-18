# Rainbow Analytics

Crash reports for Balatro mod authors.

Mods that depend on Rainbow Analytics send the crashes their own code causes to their own
authors: the error, the stack traceback, the Balatro, Steamodded and LÖVE versions and your mod
list. When a crash comes from a mod that doesn't use it, nothing is sent to anyone.

- **Sends nothing on its own.** Only mods that register with it report, and only their own crashes.
- **One notice, one switch.** The first time, a notice on the main menu says what is sent. Turn it
  off any time in Mods > Rainbow Analytics > Config.
- **Nothing personal.** A random id for this install, the crash, the versions and the mod list.
  Never your Steam id, profile name or save files.
- **The crash screen stays the same.** The report goes out in the background; if you close the
  game first, it goes the next time you start it.
- Open source (MIT), never downloads code, never updates itself.

## For mod authors

Add `"RainbowAnalytics (>=0.1.0)"` to `dependencies` in your mod's JSON metadata, then in your
main file:

```lua
local rb = Rainbow.register { key = "rbm_..." }   -- your mod key from rainbowanalytics.gg
```

Guide: https://rainbowanalytics.gg/guides/steamodded-quick-start
