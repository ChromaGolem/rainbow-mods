-- End-to-end driver: runs one loader's adapter (against the same fakes as the unit tests) with
-- real HTTP to a running Rails collector.
--   luajit tests/e2e/driver.lua <steamodded|gmod|cet> <host> <mod key>
-- Prints "E2E user_id=<install id>". Plays: session start, a usage event, an error in the mod's
-- own code (from a path under a fake home folder, to check scrubbing), quit.
local t = require("lib")
local stack, host, key = arg[1], arg[2], arg[3]

local function http(url, body)
  local path = os.tmpname()
  local f = assert(io.open(path, "wb")) f:write(body) f:close()
  local p = assert(io.popen(string.format("curl -s -o %s.out -w '%%{http_code}' -X POST -H 'Content-Type: application/json' --data-binary @%s '%s'", path, path, url)))
  local code = tonumber(p:read("*a")) or 0
  p:close()
  local out = io.open(path .. ".out", "rb")
  local text = out and out:read("*a") or ""
  if out then out:close() end
  os.remove(path) os.remove(path .. ".out")
  if code ~= 200 then io.stderr:write("HTTP " .. code .. " " .. text .. "\n") end
  return code, text
end

local hub
if stack == "steamodded" then
  local fake = require("fake_steamodded")
  local env = fake.boot({ http = http, server = host })
  local rb = fake.load_mod("BetterJokers", { key = key })
  rb:event("config:hard_mode", 1)
  Game:update(11)
  local joker = assert(load("local function calc(card) return card.ability.extra end\nreturn calc", '=[SMODS BetterJokers "jokers/home/jane/mult.lua"]'))()
  xpcall(function() joker({}) end, love.errorhandler)
  hub = Rainbow.hub
elseif stack == "gmod" then
  local fake = require("fake_gmod")
  local env = fake.boot("server", { ["rainbow/settings.json"] = '{"server":"' .. host .. '"}' }, { http = http })
  local rb = env.Rainbow.Register({ id = "myaddon", key = key, version = "1.4.0", workshop_id = "1111" })
  env.think(0)
  rb:Event("config:hard_mode", 1)
  env.think(11)
  env.run_hook("OnLuaError", "lua/myaddon/sv_init.lua:40: attempt to call a nil value (field 'Spawn')", "server",
    { { File = "lua/myaddon/sv_init.lua", Line = 40, Function = "Think" }, { File = "/home/jane/garrysmod/x.lua", Line = 1, Function = "?" } }, "My Addon", "1111")
  env.think(11)
  env.run_hook("ShutDown")
  hub = env.Rainbow.hub
elseif stack == "cet" then
  local fake = require("fake_cet")
  local env = fake.boot({ http = http, in_game = true, files = { ["settings.json"] = '{"server":"' .. host .. '"}' } })
  env.events.onInit()
  local rb = env.Rainbow.register({ id = "NightCity", key = key, version = "1.2.0" })
  env.Rainbow.hub:set_consent(true, true)
  rb:event("config:hard_mode", 1)
  pcall(rb:guard(function() error("C:\\Users\\Jane\\cyberpunk\\mods\\NightCity\\init.lua:12: vehicle was nil") end))
  env.events.onUpdate(11)
  env.events.onShutdown()
  hub = env.Rainbow.hub
end
hub:flush(true)
print("E2E user_id=" .. hub.state.install_id .. " queued=" .. hub:queued_count())
