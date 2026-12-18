-- The Steamodded adapter against a fake of the parts of Balatro, LÖVE and Steamodded it uses.
-- This checks our side of each call; it is not a run inside Balatro.
local t = require("lib")
local Core = require("rainbow_core")
local test, eq, ok, contains = t.test, t.eq, t.ok, t.contains
local fake = require("fake_steamodded")
local boot = fake.boot
local load_mod = fake.load_mod
local sent = fake.sent
local answer = fake.answer

test("loads, sends nothing until a mod registers, and fills id, name and version from the metadata", function()
  local env = boot()
  ok(type(Rainbow.register) == "function")
  Game:update(11)
  eq(#env.requests, 0)
  eq(env.game_updates, 1, "the game's own update still runs")
  local rb = load_mod("BetterJokers")
  eq(rb.id, "BetterJokers")
  eq(rb.name, "Better Jokers")
  eq(rb.version, "2.1.0")
  Game:update(11)
  local events = sent(env)
  eq(#events, 1)
  local e = events[1]
  eq(e.category, "user")
  eq(e.sdk_version, "rainbow-steamodded 0.2.0")
  eq(e.loader, "steamodded")
  eq(e.loader_version, "1.0.0~BETA-1503a")
  eq(e.host_game_version, "1.0.1o-FULL")
  eq(e.platform, "windows")
  eq(e.engine_version, "love 11.5.0")
  eq(e._url, "https://rainbowanalytics.gg/v2/" .. t.KEY_A .. "/events")
  eq(env.requests[1].opts.method, "POST")
  eq(env.requests[1].opts.headers["Content-Type"], "application/json")
  local ids = {}
  for _, m in ipairs(e.mods) do ids[m.id] = m.version end
  eq(ids.BetterJokers, "2.1.0")
  eq(ids.Steamodded, "1.0.0~BETA-1503a")
  eq(ids.Broken, nil, "mods that didn't load aren't listed")
end)

test("a crash in a registered mod's code is reported to it with run facts, then the crash screen shows", function()
  local env = boot()
  load_mod("BetterJokers")
  Game:update(11); answer(env)
  G.STATE = G.STATES.SHOP
  Game:update(0.1)
  local joker_code = assert(load("local function calc(card) return card.ability.extra.mult end\nreturn calc", '=[SMODS BetterJokers "jokers/mult.lua"]'))()
  xpcall(function() joker_code({ ability = {} }) end, love.errorhandler)
  contains(env.crash_screen, "attempt to index", "Steamodded's crash screen still runs")
  local events = sent(env)
  local errors = {}
  for _, e in ipairs(events) do if e.category == "error" then errors[#errors + 1] = e end end
  eq(#errors, 1)
  local e = errors[1]
  eq(e.severity, "critical")
  contains(e.message, '[SMODS BetterJokers "jokers/mult.lua"]:1')
  contains(e.message, "stack traceback")
  eq(e.mod_id, "BetterJokers")
  eq(e.custom_fields.fatal, true)
  eq(e.custom_fields.ante, 3)
  eq(e.custom_fields.deck, "Red Deck")
  eq(e.custom_fields.game_state, "SHOP")
  local crumbs = e.breadcrumbs or {}
  eq(crumbs[#crumbs].message, "state: SHOP")
  ok(env.files["rainbow/queue.txt"]:find("critical", 1, true), "saved before the crash screen")
end)

test("a crash in the game's own code reaches no mod", function()
  local env = boot()
  load_mod("BetterJokers")
  Game:update(11); answer(env)
  local game_code = assert(load("return function() local x = nil; return x.y end", "@card.lua"))()
  xpcall(game_code, love.errorhandler)
  eq(#sent(env), 0)
  ok(env.crash_screen)
end)

test("the crash hook comes back if something replaces the error handler", function()
  local env = boot()
  load_mod("BetterJokers")
  love.errorhandler = function(msg) env.other_handler = true end
  Game:update(0.1)
  local code = assert(load("return function() error('kaboom') end", '=[SMODS BetterJokers "main.lua"]'))()
  xpcall(code, love.errorhandler)
  ok(env.other_handler)
  Game:update(11)
  local found = false
  for _, e in ipairs(sent(env)) do if e.category == "error" then found = true end end
  ok(found)
end)

test("notice mode shows a one-time notice on the main menu", function()
  local env = boot()
  load_mod("BetterJokers")
  Game:update(0.1)
  eq(#env.overlays, 0, "not in a run")
  G.STATE = G.STATES.MENU
  G.MAIN_MENU_UI = {}
  Game:update(0.1)
  eq(#env.overlays, 1)
  local buttons = {}
  for _, node in ipairs(env.overlays[1].contents) do
    for _, child in ipairs(node.nodes or {}) do if child.button then buttons[#buttons + 1] = child.button end end
  end
  eq(table.concat(buttons, ","), "rainbow_notice_ok,rainbow_consent_none")
  G.FUNCS.rainbow_notice_ok()
  eq(G.OVERLAY_MENU, nil)
  -- next launch: no notice
  local files = env.files
  local env2 = boot({ files = files })
  load_mod("BetterJokers")
  G.STATE = G.STATES.MENU
  G.MAIN_MENU_UI = {}
  Game:update(0.1)
  eq(#env2.overlays, 0)
end)

test("ask mode: nothing is sent until the player answers on the main menu", function()
  local env = boot({ mode = "ask" })
  local rb = load_mod("BetterJokers")
  rb:event("config:hard_mode", 1)
  Game:update(11)
  eq(#env.requests, 0)
  G.STATE = G.STATES.MENU
  G.MAIN_MENU_UI = {}
  Game:update(0.1)
  eq(#env.overlays, 1)
  G.FUNCS.rainbow_consent_crashes()
  Game:update(11)
  local events = sent(env)
  eq(#events, 1)
  eq(events[1].category, "user")
end)

test("the Config tab switches crash reports, usage and development data", function()
  local env = boot()
  local rb = load_mod("BetterJokers")
  local tab = env.rainbow_meta.config_tab()
  eq(tab.n, G.UIT.ROOT)
  local toggles = {}
  for _, node in ipairs(tab.nodes) do if node.toggle then toggles[#toggles + 1] = node end end
  eq(#toggles, 3)
  eq(toggles[1].ref_table[toggles[1].ref_value], true)
  toggles[2].callback(false)
  eq(Rainbow.consent().usage, false)
  eq(Rainbow.consent().crashes, true)
  toggles[3].callback(true)
  ok(env.files["rainbow/development-machine"])
  rb:error("dev test")
  toggles[1].callback(false)
  eq(Rainbow.consent().crashes, false)
  Game:update(11)
  eq(#env.requests, 0, "off means the queue is gone too")
  toggles[1].callback(true)
  Game:update(11)
  local events = sent(env)
  ok(#events >= 1)
  eq(events[1].environment, "development")
end)

test("quitting ends the session", function()
  local env = boot()
  load_mod("BetterJokers")
  Game:update(11); answer(env)
  love.quit()
  local events = sent(env)
  eq(events[#events].category, "session_end")
end)

test("without SMODS.https, reports stay on disk and the player's log says why", function()
  local env = boot({ no_https = true })
  load_mod("BetterJokers")
  Game:update(11)
  eq(#env.requests, 0)
  contains(table.concat(env.logs, "\n"), "no SMODS.https")
  ok(Rainbow.hub:queued_count() >= 1)
end)

t.finish("steamodded")
