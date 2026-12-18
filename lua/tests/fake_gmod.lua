-- A fake of the parts of the loader API the gmod adapter uses, shared by the unit tests and
-- the end-to-end test. Pass options.http = function(url, body) return code, text end to send
-- requests for real (the end-to-end test does).
local t = require("lib")
local Core = require("rainbow_core")

local ADDON = t.root .. "/gmod/rainbow_analytics/lua/"

local function read(path)
  local f = assert(io.open(path, "rb"))
  local s = f:read("*a")
  f:close()
  return s
end

-- A fresh Lua state for one realm. data: the shared data/ folder (a listen server's client and
-- server realms share it).
local function boot(realm, data, options)
  options = options or {}
  local env = { realm = realm, data = data, requests = {}, hooks = {}, commands = {}, timers = {}, frames = {}, printed = {} }
  local clock = 100
  local G = setmetatable({}, { __index = _G })
  G._G = G
  G.SERVER = realm == "server"
  G.CLIENT = realm == "client"
  G.VERSIONSTR = "2026.11.20"
  G.BRANCH = "x86-64"
  G.AddCSLuaFile = function(path) env.cs = (env.cs or 0) + 1 end
  G.include = function(path)
    local chunk = assert(load(read(ADDON .. path), "@lua/" .. path, "t", G))
    if setfenv then setfenv(chunk, G) end
    return chunk()
  end
  G.MsgC = function(...)
    local parts = {}
    for _, v in ipairs({ ... }) do if type(v) == "string" then parts[#parts + 1] = v end end
    env.printed[#env.printed + 1] = table.concat(parts)
  end
  G.print = function(...) env.printed[#env.printed + 1] = table.concat({ ... }, " ") end
  G.Color = function(r, g, b) return { r = r, g = g, b = b } end
  G.SysTime = function() return clock end
  env.advance = function(seconds) clock = clock + seconds end
  G.file = {
    Read = function(path, where) return data[path] end,
    Write = function(path, text) data[path] = text end,
    Exists = function(path, where) return data[path] ~= nil end,
    IsDir = function(path) return data["dir:" .. path] ~= nil end,
    CreateDir = function(path) data["dir:" .. path] = true end,
    Delete = function(path) data[path] = nil end,
  }
  G.HTTP = function(req)
    if options.http then
      local code, text = options.http(req.url, req.body)
      env.real = (env.real or 0) + 1
      req.success(code, text, {})
      return true
    end
    env.requests[#env.requests + 1] = req
    return true
  end
  G.system = { IsWindows = function() return true end, IsOSX = function() return false end, IsLinux = function() return false end }
  G.util = {
    JSONToTable = function(s) local ok2, v = pcall(Core.json.decode, s) return ok2 and v or nil end,
    SHA256 = function() return nil end,
  }
  G.engine = {
    GetAddons = function()
      return options.addons or {
        { title = "My Addon", wsid = "1111", mounted = true, updated = 1765000000 },
        { title = "Other Addon", wsid = "2222", mounted = true, updated = 1764000000 },
        { title = "Not mounted", wsid = "3333", mounted = false, updated = 1 },
      }
    end,
    ActiveGamemode = function() return "terrortown" end,
  }
  G.game = { GetMap = function() return "ttt_minecraft_b5" end, SinglePlayer = function() return false end }
  G.player = { GetAll = function() return { 1, 2, 3 } end }
  G.IsValid = function(v) return v ~= nil end
  G.hook = {
    Add = function(name, id, fn) env.hooks[name] = env.hooks[name] or {} env.hooks[name][id] = fn end,
    Run = function(name, ...) for _, fn in pairs(env.hooks[name] or {}) do fn(...) end end,
  }
  env.run_hook = function(name, ...) return G.hook.Run(name, ...) end
  G.concommand = { Add = function(name, fn) env.commands[name] = fn end }
  G.timer = { Simple = function(delay, fn) env.timers[#env.timers + 1] = fn end }
  G.FCVAR_ARCHIVE = 128
  env.convars = {}
  env.convar_callbacks = {}
  G.CreateConVar = function(name, default)
    local value = options.convars and options.convars[name] or default
    env.convars[name] = value
    return {
      GetBool = function() return env.convars[name] == "1" end,
      GetString = function() return env.convars[name] end,
    }
  end
  G.cvars = { AddChangeCallback = function(name, fn) env.convar_callbacks[name] = fn end }
  -- what typing "name value" in the server console does
  env.set_convar = function(name, value)
    local old = env.convars[name]
    env.convars[name] = value
    if old ~= value and env.convar_callbacks[name] then env.convar_callbacks[name](name, old, value) end
  end
  -- The game's networking: client messages go to options.network.server's receivers
  local network = options.network or {}
  env.receivers = {}
  G.util.AddNetworkString = function(name) env.net_strings = (env.net_strings or 0) + 1 end
  local outgoing
  G.net = {
    Start = function(name) outgoing = { name = name, values = {} } end,
    WriteString = function(s) outgoing.values[#outgoing.values + 1] = s end,
    SendToServer = function()
      env.net_sent = (env.net_sent or 0) + 1
      local server = network.server
      if server and server.receivers[outgoing.name] then
        local values, i = outgoing.values, 0
        server.G.net.ReadString = function() i = i + 1 return values[i] or "" end
        server.receivers[outgoing.name](0, options.player or { EntIndex = function() return 2 end })
      end
    end,
    Receive = function(name, fn) env.receivers[name] = fn end,
  }
  G.game.IsDedicated = function() return true end
  G.IsValid = function(v) return v ~= nil end
  G.FILL, G.BOTTOM, G.RIGHT = 1, 2, 3
  G.spawnmenu = { AddToolMenuOption = function(...) env.tool_menu = { ... } end }
  G.Rainbow = nil
  env.G = G
  env.Rainbow = G.include("autorun/rainbow_analytics.lua") or G.Rainbow
  env.Rainbow = G.Rainbow
  env.think = function(seconds)
    env.advance(seconds or 0)
    env.run_hook("Think")
  end
  env.sent = function()
    local out = {}
    for _, r in ipairs(env.requests) do
      for _, e in ipairs(Core.json.decode(r.body)) do e._url = r.url out[#out + 1] = e end
    end
    return out
  end
  env.answer = function(code)
    local open = env.requests
    env.requests = {}
    for _, r in ipairs(open) do r.success(code or 200, "{}", {}) end
  end
  return env
end

return { boot = boot }
