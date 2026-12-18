-- End-to-end driver for the Lua 5.4 stacks that send through Rainbow's native relay helper:
--   lua5.4 tests/e2e/driver_relay.lua <bg3|ue4ss> <work folder> <mod key> setup   prints RELAY=<folder>
--   lua5.4 tests/e2e/driver_relay.lua <bg3|ue4ss> <work folder> <mod key> play    with the helper running
-- "play" is two game launches: the first sends a session start, a usage event and an error in
-- the mod's own code, then the game "quits" without a session end (neither runtime tells mods
-- about quitting); the second launch sends that session's end from its last heartbeat.
local t = require("lib")
local stack, work, key, step = arg[1], arg[2], arg[3], arg[4]

local function relay_dir()
  if stack == "bg3" then return work .. "/se/RainbowAnalytics/relay" end
  return work .. "/game/Mods/RainbowAnalytics/relay"
end

if step == "setup" then
  if stack == "bg3" then
    assert(os.execute("mkdir -p '" .. relay_dir() .. "'"))
  else
    require("fake_ue4ss").install(work .. "/game")
  end
  print("RELAY=" .. relay_dir())
  return
end

-- Real time passes so the helper can answer; the fake clocks move one second per step
local function settle(hub, step_fn)
  for _ = 1, 400 do
    step_fn()
    if hub:queued_count() == 0 then return end
    os.execute("sleep 0.05")
  end
end

local hub
if stack == "bg3" then
  local boot = require("fake_bg3").boot
  local shared = { files = {}, clock = os.time(), mono = 1000 }
  local env = boot({ dir = work .. "/se", shared = shared })
  env.Ext.IO.SaveFile("RainbowAnalytics/settings.json", "{}")
  local rb = env.Rainbow.register({ id = "BetterCamp", key = key, uuid = "bbbb" })
  env.Rainbow.set_sending(true, true)
  env.session_loaded()
  rb:event("config:hard_mode", 1)
  local listener = rb:guard(env.load_mod("BetterCamp", "return function(level) local camp = nil return camp.tent end")())
  pcall(listener, "WLD_Main_A")
  env.tick(61) -- a heartbeat, so the next launch knows how long this session lasted
  settle(env.Rainbow.hub, function() env.tick(1) end)
  local first = env.Rainbow.hub:queued_count()
  -- the second launch
  local again = boot({ dir = work .. "/se", shared = shared })
  again.Rainbow.register({ id = "BetterCamp", key = key, uuid = "bbbb" })
  again.session_loaded()
  settle(again.Rainbow.hub, function() again.tick(1) end)
  hub = again.Rainbow.hub
  print("E2E first launch queued=" .. first)
else
  local fake = require("fake_ue4ss")
  local game = { dir = work .. "/game", mods = work .. "/game/Mods/", relay = relay_dir() .. "/" }
  local mod = fake.load_mod(game, "BroomTweaks")
  local Rainbow = mod.require("RainbowAnalytics")
  fake.write(game.mods .. "RainbowAnalytics/settings.ini", "[Rainbow]\nDevelopment=false\n")
  local rb = Rainbow.register({ id = "BroomTweaks", key = key, version = "1.3.0" })
  rb:event("config:hard_mode", 1)
  pcall(rb:guard(mod.script("return function(self) local broom = nil return broom.Speed end")()), {})
  mod.run(61)
  settle(Rainbow.hub, function() mod.run(1) end)
  local first = Rainbow.hub:queued_count()
  local again = fake.load_mod(game, "BroomTweaks")
  local R2 = again.require("RainbowAnalytics")
  R2.register({ id = "BroomTweaks", key = key, version = "1.3.0" })
  settle(R2.hub, function() again.run(1) end)
  hub = R2.hub
  print("E2E first launch queued=" .. first)
end
print("RELAY=" .. relay_dir())
print("E2E user_id=" .. hub.state.install_id .. " queued=" .. hub:queued_count())
