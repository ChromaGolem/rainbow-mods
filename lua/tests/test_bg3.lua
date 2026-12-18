-- The Baldur's Gate 3 (Script Extender) adapter against a fake of the Script Extender API it
-- uses, under Lua 5.4. This checks our side of each call; it is not a run inside the game.
local t = require("lib")
local Core = require("rainbow_core")
local test, eq, ok, contains = t.test, t.eq, t.ok, t.contains
local boot = require("fake_bg3").boot

local function batch(r) return Core.json.decode(r.body) end

test("nothing is written for the helper before the notice; OK sends the batch through the relay", function()
  local env = boot()
  local rb = env.Rainbow.register({ id = "BetterCamp", key = t.KEY_A, uuid = "bbbb" })
  env.session_loaded()
  rb:event("config:hard_mode", 1)
  env.tick(11)
  eq(env.request(), nil, "no request before the notice")
  -- the notice window
  local w = env.windows[1]
  ok(w, "notice window opened")
  local text, buttons = {}, {}
  for _, item in ipairs(w.items) do
    if item.kind == "text" then text[#text + 1] = item.label end
    if item.kind == "button" then buttons[#buttons + 1] = item end
  end
  contains(table.concat(text, "\n"), "Better Camp")
  contains(table.concat(text, "\n"), "!rainbow off")
  eq(buttons[1].label, "OK, send error reports")
  buttons[1].OnClick()
  ok(w.destroyed, "window closed")
  env.tick(1)
  local r = env.request()
  ok(r, "a request for the helper")
  eq(r.key, t.KEY_A)
  local events = batch(r)
  eq(events[1].category, "user")
  eq(events[1].sdk_version, "rainbow-bg3 0.2.0")
  eq(events[1].loader, "bg3se")
  eq(events[1].loader_version, "27")
  eq(events[1].host_game_version, "4.1.1.6848561")
  eq(events[1].host_game, "baldurs-gate-3")
  eq(events[1].build, "1.4.0.2", "version from the mod's meta.lsx")
  local ids = {}
  for _, m in ipairs(events[1].mods) do ids[#ids + 1] = m.id .. "@" .. m.version end
  table.sort(ids)
  eq(table.concat(ids, ","), "Better Camp@1.4.0.2,BetterCamp@1.4.0.2,Rainbow Analytics@0.2.0.0,ScriptExtender@27")
  ok(events[1].modpack_hash, "Lua 5.4 hashes the mod list itself")
  -- the helper answers; the queue empties
  env.respond(200)
  env.tick(1)
  eq(env.Rainbow.hub:queued_count(), 0)
end)

test("guarded functions report errors in the author's files, and still raise them", function()
  local env = boot()
  local rb = env.Rainbow.register({ id = "BetterCamp", key = t.KEY_A, uuid = "bbbb" })
  env.Rainbow.set_sending(true, false)
  env.session_loaded()
  local chunk = env.load_mod("BetterCamp", "return function(level) local camp = nil return camp.tent end")
  local listener = rb:guard(chunk())
  local okay, err = pcall(listener, "WLD_Main_A")
  ok(not okay)
  contains(err, '[string "BetterCamp/BootstrapServer.lua"]:1:')
  env.tick(11)
  local r = env.request()
  local errors = {}
  for _, e in ipairs(batch(r)) do if e.category == "error" then errors[#errors + 1] = e end end
  eq(#errors, 1)
  eq(errors[1].mod_id, "BetterCamp")
  contains(errors[1].message, "attempt to index")
  contains(errors[1].message, "stack traceback")
end)

test("the folder from meta.lsx marks the mod's own stack frames (Script Extender drops the _uuid)", function()
  local env = boot()
  local rb = env.Rainbow.register({ id = "BetterCamp", key = t.KEY_A, uuid = "bbbb" })
  local blamed = env.Rainbow.hub:blame('[string "BetterCamp/Server/Camp.lua"]:40: bad argument')
  eq(#blamed, 1)
  eq(blamed[1], rb)
  eq(#env.Rainbow.hub:blame('[string "OtherMod/Server/Camp.lua"]:40: bad argument'), 0)
end)

test("Turn them off sends nothing and remembers it; !rainbow on turns it back on", function()
  local env = boot()
  local rb = env.Rainbow.register({ id = "BetterCamp", key = t.KEY_A })
  env.session_loaded()
  for _, item in ipairs(env.windows[1].items) do
    if item.label == "Turn them off" then item.OnClick() end
  end
  rb:event("x", 1)
  env.tick(11)
  eq(env.request(), nil)
  eq(env.Rainbow.consent().crashes, false)
  -- a later run reads the same choice and shows no notice
  local again = boot({ shared = env.shared })
  again.Rainbow.register({ id = "BetterCamp", key = t.KEY_A })
  again.session_loaded()
  eq(#again.windows, 0, "no second notice")
  eq(again.Rainbow.consent().crashes, false)
  again.commands.rainbow("rainbow", "on")
  eq(again.Rainbow.consent().crashes, true)
end)

test("no answer from the helper counts as offline: events stay queued and go later", function()
  local env = boot()
  local rb = env.Rainbow.register({ id = "BetterCamp", key = t.KEY_A })
  env.Rainbow.set_sending(true, true)
  env.session_loaded()
  rb:event("x", 1)
  env.tick(11)
  local first = env.request()
  ok(first)
  for _ = 1, 4 do env.tick(10) end
  ok(env.Rainbow.hub:queued_count() > 0, "still queued")
  eq(env.Rainbow.relay.timed_out, 1)
  -- the next try writes a new request id; answering the old one does nothing
  env.Rainbow.hub:retry_now()
  env.tick(11)
  local second = env.request()
  ok(second.id ~= first.id, "a new request id")
  env.respond(200)
  env.tick(1)
  eq(env.Rainbow.hub:queued_count(), 0)
end)

test("the server's rate limit answer pauses sending", function()
  local env = boot()
  local rb = env.Rainbow.register({ id = "BetterCamp", key = t.KEY_A })
  env.Rainbow.set_sending(true, true)
  env.session_loaded()
  env.tick(11)
  env.respond(200, '{"rate_limited":true,"retry_after":120,"dropped":0}', 120)
  env.tick(1)
  rb:event("x", 1)
  env.tick(11)
  local r = env.request()
  eq(#batch(r), 1, "the old request is still the last one written")
  ok(env.Rainbow.hub.queues[t.KEY_A].paused_until > env.shared.clock, "paused")
end)

test("the server context shares the install id and choice, and sends no sessions", function()
  local client = boot()
  client.Rainbow.register({ id = "BetterCamp", key = t.KEY_A })
  client.Rainbow.set_sending(true, true)
  client.session_loaded()
  local server = boot({ context = "server", shared = client.shared })
  local rb = server.Rainbow.register({ id = "BetterCamp", key = t.KEY_A })
  server.session_loaded()
  eq(#server.windows, 0, "the notice is the client's")
  eq(server.Rainbow.hub.state.install_id, client.Rainbow.hub.state.install_id)
  rb:error("Couldn't find the camp chest")
  server.tick(11)
  local r = server.request()
  local cats = {}
  for _, e in ipairs(batch(r)) do cats[#cats + 1] = e.category end
  eq(table.concat(cats, ","), "error")
  client.tick(11)
  ok(client.request(), "the client writes its own request file")
end)

test("!rainbow dev on sends this computer's events to Development data", function()
  local env = boot()
  local rb = env.Rainbow.register({ id = "BetterCamp", key = t.KEY_A })
  env.Rainbow.set_sending(true, true)
  env.commands.rainbow("rainbow", "dev", "on")
  env.session_loaded()
  rb:event("x", 1)
  env.tick(11)
  eq(batch(env.request())[1].environment, "development")
end)

t.finish("bg3 (" .. _VERSION .. ")")
