-- The Cyber Engine Tweaks adapter against a fake of the CET, Codeware and Red Http Client APIs it
-- uses. This checks our side of each call; it is not a run inside Cyberpunk 2077.
local t = require("lib")
local Core = require("rainbow_core")
local test, eq, ok, contains = t.test, t.eq, t.ok, t.contains
local fake = require("fake_cet")
local boot = fake.boot

test("GetMod returns the library; nothing is sent before the player says yes", function()
  local env = boot()
  env.events.onInit()
  local rb = env.Rainbow.register({ id = "MyMod", key = t.KEY_A, version = "1.2.0" })
  ok(env.Rainbow.hub:needs_answer())
  rb:event("config:hard_mode", 1)
  env.events.onUpdate(11)
  eq(#env.requests, 0)
  -- the overlay opens: the window asks
  env.events.onOverlayOpen()
  env.events.onDraw()
  contains(env.window_text, "MyMod")
  eq(table.concat(env.buttons, ","), "Send error reports and usage,Error reports only,Send nothing")
  env.press = "Send error reports and usage"
  env.buttons = {}
  env.events.onDraw()
  ok(not env.Rainbow.hub:needs_answer())
  rb:event("config:hard_mode", 1)
  env.events.onUpdate(11)
  local events = env.sent()
  eq(events[1].category, "user")
  eq(events[1].sdk_version, "rainbow-cet 0.1.0")
  eq(events[1].loader, "cet")
  eq(events[1].loader_version, "1.35.1")
  eq(events[1].host_game_version, "2.51")
  eq(events[1].build, "1.2.0")
  eq(env.requests[1].headers[1].value, "application/json")
  eq(#env.requests, 1, "one request at a time")
  env.respond(200)
  eq(#env.requests, 0)
end)

test("guarded functions report errors to their mod and still raise them for CET's log", function()
  local env = boot({ in_game = true })
  env.events.onInit()
  local rb = env.Rainbow.register({ id = "MyMod", key = t.KEY_A })
  env.Rainbow.hub:set_consent(true, false)
  local update = rb:guard(function(dt) local vehicle = nil return vehicle.speed * dt end)
  local okay, err = pcall(update, 0.016)
  ok(not okay)
  contains(err, "attempt to index")
  env.events.onUpdate(11)
  local errs = {}
  for _, e in ipairs(env.sent()) do if e.category == "error" then errs[#errs + 1] = e end end
  eq(#errs, 1)
  eq(errs[1].mod_id, "MyMod")
  eq(errs[1].custom_fields.in_game, true)
end)

test("held error reports go out after a later yes", function()
  local env = boot()
  env.events.onInit()
  local rb = env.Rainbow.register({ id = "MyMod", key = t.KEY_A })
  pcall(rb:guard(function() error("before consent") end))
  eq(#env.Rainbow.hub:held_reports(), 1)
  env.Rainbow.hub:set_consent(true, false)
  env.events.onUpdate(11)
  local found = false
  for _, e in ipairs(env.sent()) do if e.category == "error" then found = e.message:find("before consent", 1, true) ~= nil end end
  ok(found)
end)

test("without Red Http Client, reports stay in the mod folder and the window says so", function()
  local env = boot({ no_http = true })
  env.events.onInit()
  local rb = env.Rainbow.register({ id = "MyMod", key = t.KEY_A })
  env.Rainbow.hub:set_consent(true, true)
  rb:event("x", 1)
  env.events.onUpdate(11)
  eq(#env.requests, 0)
  ok(env.files["rainbow-queue.txt"] and env.files["rainbow-queue.txt"]:find("rbm_", 1, true))
  env.events.onOverlayOpen()
  env.G.Rainbow = env.Rainbow
  env.Rainbow.show_settings()
  env.events.onDraw()
  contains(env.window_text, "Red Http Client isn't installed")
end)

test("Native Settings UI gets a Rainbow tab when installed", function()
  local calls = {}
  local ns = {
    addTab = function(path, label) calls[#calls + 1] = "tab " .. path end,
    addSubcategory = function(path) calls[#calls + 1] = "sub " .. path end,
    addSwitch = function(path, label, desc, current, default, cb) calls[#calls + 1] = "switch " .. label calls[label] = cb end,
  }
  local env = boot({ mods = { nativeSettings = ns } })
  env.events.onInit()
  env.Rainbow.register({ id = "MyMod", key = t.KEY_A })
  eq(calls[1], "tab /rainbow")
  calls["Send error reports"](true)
  eq(env.Rainbow.consent().crashes, true)
  calls["Send error reports"](false)
  eq(env.Rainbow.consent().crashes, false)
end)

test("the development switch survives a restart", function()
  local env = boot()
  env.events.onInit()
  env.Rainbow.register({ id = "MyMod", key = t.KEY_A })
  env.Rainbow.hub:set_consent(true, false)
  env.Rainbow.show_settings()
  env.events.onOverlayOpen()
  env.toggle = "I make mods (send to Development data)"
  env.events.onDraw()
  local env2 = boot({ files = env.files })
  env2.events.onInit()
  env2.Rainbow.register({ id = "MyMod", key = t.KEY_A })
  env2.events.onUpdate(11)
  local events = env2.sent()
  eq(events[#events].environment, "development")
  eq(events[#events].user_id, env.Rainbow.hub.state.install_id)
end)

test("shutdown ends the session", function()
  local env = boot()
  env.events.onInit()
  env.Rainbow.register({ id = "MyMod", key = t.KEY_A })
  env.Rainbow.hub:set_consent(true, false)
  env.events.onUpdate(11)
  env.respond(200)
  env.events.onShutdown()
  local events = env.sent()
  eq(events[#events].category, "session_end")
end)

t.finish("cet")
