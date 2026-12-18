-- A fake of the parts of Norbyte's Script Extender (Baldur's Gate 3) the bg3 adapter uses, shared
-- by the unit tests and the end-to-end test. Runs under Lua 5.4, like Script Extender. Mods get
-- their own environment the way Script Extender's ModLoader builds it (no io, os or package), and
-- chunks are named "<folder>/<file>.lua" as Script Extender names them.
--   boot{ context = "client"|"server", files = {}, dir = "/tmp/x" (real files, for the e2e) }
local t = require("lib")

local LUA_DIR = t.root .. "/bg3/RainbowAnalytics/Mods/RainbowAnalytics/ScriptExtender/Lua/"

local function slurp(path)
  local f = assert(io.open(path, "rb"))
  local s = f:read("a")
  f:close()
  return s
end

local function event()
  local e = { subs = {} }
  function e:Subscribe(fn) self.subs[#self.subs + 1] = fn return #self.subs end
  function e:fire(arg) for _, fn in ipairs(self.subs) do fn(arg) end end
  return e
end

local function boot(options)
  options = options or {}
  local shared = options.shared or { files = options.files or {}, clock = 1800000000, mono = 5000 }
  local env_state = { printed = {}, windows = {}, commands = {}, shared = shared }
  local context = options.context or "client"

  -- Ext.IO: the Script Extender folder, in memory unless the e2e passes a real folder
  local IO = {}
  if options.dir then
    IO.LoadFile = function(path)
      local f = io.open(options.dir .. "/" .. path, "rb")
      if not f then return nil end
      local s = f:read("a") f:close() return s
    end
    IO.SaveFile = function(path, text)
      local full = options.dir .. "/" .. path
      os.execute("mkdir -p '" .. full:match("^(.*)/[^/]*$") .. "'")
      local f = assert(io.open(full, "wb")) f:write(text) f:close() return true
    end
  else
    IO.LoadFile = function(path) return shared.files[path] end
    IO.SaveFile = function(path, text) shared.files[path] = text return true end
  end

  local mods = options.mods or {
    { uuid = "aaaa", Name = "GustavDev", Author = "LS", ModVersion = { 4, 1, 1, 0 }, Directory = "GustavDev" },
    { uuid = "3946839f-393b-44da-8a40-48334748a5b9", Name = "Rainbow Analytics", Author = "Chroma Golem", ModVersion = { 0, 2, 0, 0 }, Directory = "RainbowAnalytics" },
    { uuid = "bbbb", Name = "Better Camp", Author = "someone", ModVersion = { 1, 4, 0, 2 }, Directory = "BetterCamp_bbbbbbbb-bbbb-bbbb-bbbb-bbbbbbbbbbbb" },
  }
  local by_uuid = {}
  for _, m in ipairs(mods) do by_uuid[m.uuid] = m end

  local events = { Tick = event(), SessionLoaded = event() }
  local Ext = {
    IsServer = function() return context == "server" end,
    IsClient = function() return context == "client" end,
    IO = IO,
    Timer = {
      ClockEpoch = function() return shared.clock end,
      MonotonicTime = function() return shared.mono end,
    },
    Utils = {
      GameVersion = function() return "4.1.1.6848561" end,
      Version = function() return 27 end,
      Print = function(...) env_state.printed[#env_state.printed + 1] = table.concat({ ... }, " ") end,
      LoadString = function(text, name) return load(text, name) end,
    },
    Log = { PrintWarning = function(...) env_state.printed[#env_state.printed + 1] = "W " .. table.concat({ ... }, " ") end },
    Mod = {
      GetLoadOrder = function() local out = {} for i, m in ipairs(mods) do out[i] = m.uuid end return out end,
      GetMod = function(uuid)
        local m = by_uuid[uuid]
        return m and { Info = { Name = m.Name, Author = m.Author, ModVersion = m.ModVersion, Directory = m.Directory } } or nil
      end,
    },
    Events = events,
    RegisterConsoleCommand = function(name, fn) env_state.commands[name] = fn end,
  }
  if context == "client" then
    Ext.IMGUI = {
      NewWindow = function(title)
        local w = { title = title, items = {}, Open = true }
        local function add(kind)
          return function(self, label, value)
            local item = { kind = kind, label = label, value = value }
            self.items[#self.items + 1] = item
            return item
          end
        end
        w.AddText, w.AddButton, w.AddCheckbox, w.AddSeparator = add("text"), add("button"), add("checkbox"), add("separator")
        function w:Destroy() self.destroyed = true end
        env_state.windows[#env_state.windows + 1] = w
        return w
      end,
    }
  end

  -- The global environment Script Extender gives every Lua state: no io, os, package
  local G = {
    _VERSION = _VERSION, type = type, tostring = tostring, tonumber = tonumber, pairs = pairs, ipairs = ipairs,
    error = error, next = next, pcall = pcall, xpcall = xpcall, select = select, setmetatable = setmetatable,
    getmetatable = getmetatable, rawget = rawget, rawset = rawset, assert = assert, collectgarbage = collectgarbage,
    string = string, math = math, table = table, coroutine = coroutine, utf8 = utf8,
    debug = { traceback = debug.traceback, getinfo = debug.getinfo },
    load = Ext.Utils.LoadString,
  }
  G._G = G
  G.Mods = {}
  -- ModLoader:CreateModEnv
  local env = setmetatable({ Ext = Ext, ModuleUUID = "3946839f-393b-44da-8a40-48334748a5b9", print = Ext.Utils.Print }, { __index = G })
  env._G = env
  G.Mods.RainbowAnalytics = env
  G.require = function(name) return Ext.Require(name:gsub("%.", "/") .. ".lua") end
  local loaded = {}
  Ext.Require = function(file)
    if loaded[file] ~= nil then return loaded[file] end
    local chunk = assert(load(slurp(LUA_DIR .. file), "RainbowAnalytics/" .. file, "t", env))
    loaded[file] = chunk() or true
    return loaded[file]
  end
  local chunk = assert(load(slurp(LUA_DIR .. "Bootstrap" .. (context == "server" and "Server" or "Client") .. ".lua"),
    "RainbowAnalytics/Bootstrap.lua", "t", env))
  chunk()
  env_state.G, env_state.env, env_state.Ext = G, env, Ext
  env_state.Rainbow = env.Rainbow
  env_state.tick = function(dt)
    shared.clock = shared.clock + math.floor(dt)
    shared.mono = shared.mono + dt * 1000
    events.Tick:fire({ Time = { DeltaTime = dt } })
  end
  env_state.session_loaded = function() events.SessionLoaded:fire({}) end
  -- An author's mod: its own environment, chunks named "<folder>/<file>"
  env_state.load_mod = function(folder, source)
    local menv = setmetatable({ Ext = Ext }, { __index = G })
    menv._G = menv
    return assert(load(source, folder .. "/BootstrapServer.lua", "t", menv))
  end
  -- Answers the relay request the way the helper does
  env_state.request = function()
    local text = IO.LoadFile("RainbowAnalytics/relay/bg3-" .. context .. ".request")
    return env_state.Rainbow.Core.parse_relay(text)
  end
  env_state.respond = function(status, body, retry_after)
    local r = env_state.request()
    assert(r, "no request to answer")
    IO.SaveFile("RainbowAnalytics/relay/bg3-" .. context .. ".response",
      "RAINBOW-RELAY 1\nid: " .. r.id .. "\nstatus: " .. (status or 200) .. "\n" .. (retry_after and ("retry-after: " .. retry_after .. "\n") or "") .. "\n" .. (body or "{}"))
    return r
  end
  return env_state
end

return { boot = boot }
