-- A fake of the UE4SS globals the ue4ss adapter uses (Lua 5.4, like UE4SS), shared by the unit
-- tests and the end-to-end test. The package is copied into a temporary game folder so the
-- relay files are real files the C helper can read.
--   game = fake.install()          a fresh copy of ue4ss/Mods in a temp folder
--   mod = fake.load_mod(game, "MyMod")   a new Lua state for one mod; mod.require("RainbowAnalytics")
local t = require("lib")
local M = {}

function M.install(dir)
  dir = dir or os.tmpname()
  os.remove(dir)
  assert(os.execute("mkdir -p '" .. dir .. "' && cp -r '" .. t.root .. "/ue4ss/Mods' '" .. dir .. "/Mods'"))
  return { dir = dir, mods = dir .. "/Mods/", relay = dir .. "/Mods/RainbowAnalytics/relay/" }
end

function M.read(path)
  local f = io.open(path, "rb")
  if not f then return nil end
  local s = f:read("a")
  f:close()
  return s
end

function M.write(path, text)
  local f = assert(io.open(path, "wb"))
  f:write(text)
  f:close()
end

-- One UE4SS Lua mod: its own globals, as UE4SS gives every mod its own Lua state
function M.load_mod(game, folder)
  local mod = { printed = {}, loops = {}, folder = folder }
  local G = setmetatable({}, { __index = _G })
  G._G = G
  G.print = function(s) mod.printed[#mod.printed + 1] = s end
  G.LoopAsync = function(ms, fn) mod.loops[#mod.loops + 1] = { ms = ms, fn = fn } end
  G.ExecuteInGameThread = function(fn) fn() end
  G.UE4SS = { GetVersion = function() return 3, 0, 1 end }
  G.UnrealVersion = { GetMajor = function() return 4 end, GetMinor = function() return 27 end }
  local loaded = {}
  G.require = function(name)
    if loaded[name] then return loaded[name] end
    local path = game.mods .. "shared/" .. name .. ".lua"
    local chunk = assert(loadfile(path, "t", G))
    loaded[name] = chunk()
    return loaded[name]
  end
  mod.G = G
  mod.require = G.require
  -- Runs the library's LoopAsync once per second of game time
  mod.run = function(seconds)
    for _ = 1, seconds do
      for _, l in ipairs(mod.loops) do l.fn() end
    end
  end
  -- Code that lives in this mod's Scripts folder, so stack traces name Mods/<folder>/Scripts
  mod.script = function(source)
    return assert(load(source, "@" .. game.mods .. folder .. "/Scripts/main.lua", "t", G))
  end
  return mod
end

-- The helper's side, for unit tests: answer the request in one channel
function M.respond(game, channel, status, body)
  local Core = require("rainbow_core")
  local r = Core.parse_relay(M.read(game.relay .. channel .. ".request"))
  assert(r, "no request in " .. channel)
  M.write(game.relay .. channel .. ".response", "RAINBOW-RELAY 1\nid: " .. r.id .. "\nstatus: " .. (status or 200) .. "\n\n" .. (body or "{}"))
  return r
end

return M
