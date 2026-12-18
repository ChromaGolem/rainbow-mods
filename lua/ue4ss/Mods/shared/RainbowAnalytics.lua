--[[
Rainbow Analytics for UE4SS Lua mods (Hogwarts Legacy): error reports for mod authors.

A library. On its own it sends nothing. When a UE4SS Lua mod registers with it, Lua errors in
that mod's guarded functions reach its author with the stack trace, the game and UE4SS versions
and the player's mod list. Before the first report the player sees a one-time notice (OK sends,
Cancel turns it off); Mods\RainbowAnalytics\relay\consent.txt holds the answer (on / off).

UE4SS gives every Lua mod its own Lua state, so each mod that uses Rainbow loads its own copy of
this file; they share one install id, the player's choice, and the helper that sends (Rainbow's
small C++ mod, Mods\RainbowAnalytics\dlls\main.dll, because UE4SS Lua can't make web requests).

For mod authors, in Scripts\main.lua (list Rainbow Analytics as a requirement on Nexus):

  local ok, Rainbow = pcall(require, "RainbowAnalytics")
  local rb = ok and Rainbow.register { id = "MyMod", key = "rbm_...", version = "1.2.0" } or nil
  local function guard(fn) return rb and rb:guard(fn) or fn end

  RegisterHook("/Script/Engine.PlayerController:ClientRestart", guard(function(self, pawn) ... end))
  RegisterKeyBind(Key.F6, guard(function() ... end))

Guide: https://rainbowanalytics.gg/guides/ue4ss-quick-start
Source: lua/ue4ss in https://github.com/ChromaGolem/rainbow-mods (MIT)
]]

local VERSION = "0.2.0"

-- Mods\shared\RainbowAnalytics.lua -> Mods\
local here = debug.getinfo(1, "S").source:gsub("^@", ""):gsub("\\", "/")
local MODS = here:match("^(.*/)shared/[^/]+$") or "Mods/"
local LIB = MODS .. "RainbowAnalytics/"
local RELAY = LIB .. "relay/"

local Core = dofile(MODS .. "shared/RainbowAnalytics/rainbow_core.lua")

local Rainbow = { VERSION = VERSION, Core = Core }

local function log(level, message)
  if level == "verbose" then return end
  print(tostring(message) .. "\n")
end

local function read_file(path)
  local f = io.open(path, "rb")
  if not f then return nil end
  local text = f:read("a")
  f:close()
  return text
end

local function write_file(path, text)
  local f = assert(io.open(path, "wb"))
  f:write(text)
  f:close()
end

local function ini(name)
  local text = read_file(LIB .. "settings.ini") or ""
  for line in text:gmatch("[^\r\n]+") do
    local k, v = line:match("^%s*([%w_]+)%s*=%s*(.-)%s*$")
    if k == name then return v end
  end
  return nil
end

-- The helper's answer to the notice: "on", "off", or nil before the player has seen it
local function consent_file()
  local text = read_file(RELAY .. "consent.txt") or ""
  return text:match("^(o[nf]f?)")
end

-- What the helper found out for us: the game's version, the installed mods
local function host_info()
  local t = Core.parse_relay(read_file(RELAY .. "host.txt")) or {}
  return t
end

local function game_version()
  local v = host_info().game_version
  return (v and v ~= "") and v or nil
end

local function ue4ss_version()
  local ok, a, b, c = pcall(function() return UE4SS.GetVersion() end)
  if ok and a then return string.format("%d.%d.%d", a, b or 0, c or 0) end
  return nil
end

local function loaded_mods()
  local list = { { id = "UE4SS", version = ue4ss_version() or "0" } }
  local text = read_file(RELAY .. "mods.txt") or ""
  for kind, name in text:gmatch("\n(%a+) ([^\r\n]+)") do
    if (kind == "ue4ss" or kind == "pak") and name ~= "RainbowAnalytics" then
      list[#list + 1] = { id = (kind == "pak" and "pak:" or "") .. name, version = "0" }
    end
  end
  return list
end

local hub, relay, channel

local function install_id(new_uuid)
  local id = (read_file(RELAY .. "install-id.txt") or ""):match("^[%x%-]+")
  if not id or #id < 32 then
    id = new_uuid()
    pcall(write_file, RELAY .. "install-id.txt", id .. "\n")
  end
  return id
end

local function make_hub(id)
  channel = "ue4ss-" .. tostring(id):gsub("[^%w%-_]", "_")
  relay = Core.file_relay({
    channel = channel,
    read = function(name) return read_file(RELAY .. name) end,
    write = function(name, text) write_file(RELAY .. name, text) end,
    now = os.time,
    timeout = 30,
  })
  hub = Core.new_hub({
    sdk_version = "rainbow-ue4ss " .. VERSION,
    loader = "ue4ss",
    host_game = Rainbow.host_game,
    mode = "notice",
    server = ini("Server"),
    store = {
      read = function(name) return read_file(RELAY .. channel .. "." .. name) end,
      write = function(name, text) write_file(RELAY .. channel .. "." .. name, text) end,
    },
    post = function(url, body, done)
      if consent_file() == "off" then return done(0, "turned off", {}) end
      relay.post(url, body, done)
    end,
    now = os.time,
    log = log,
    device = function()
      local ok, engine = pcall(function() return UnrealVersion.GetMajor() .. "." .. UnrealVersion.GetMinor() end)
      return { platform = "windows", os_version = "windows 0.0.0", device = "unknown", manufacturer = "unknown",
        engine_version = "unreal " .. (ok and engine or "0") }
    end,
    mods = loaded_mods,
    host_game_version = game_version,
    loader_version = ue4ss_version,
    development = function() return (ini("Development") or ""):lower() == "true" end,
    install_id = install_id,
  })
  Rainbow.hub, Rainbow.relay = hub, relay
  relay.token = hub:new_uuid()
end

-- Which game this is. Hogwarts Legacy is the one Rainbow has a page for; set Rainbow.host_game
-- before register() to use the library in another UE4SS game.
Rainbow.host_game = "hogwarts-legacy"

local applied
local function apply_consent()
  local c = consent_file()
  if c == applied then return end
  applied = c
  if c == "off" then
    if hub:consent().crashes then hub:set_consent(false, false) end
  elseif c == "on" then
    if not hub:consent().crashes then hub:set_consent(true, true) end
    hub.state.notice_shown = true
    hub:retry_now()
  end
end

local function tick(dt)
  local ok, err = pcall(function()
    apply_consent()
    relay:poll()
    hub:tick(dt)
  end)
  if not ok and not Rainbow._warned then
    Rainbow._warned = true
    log("warning", "[Rainbow] " .. tostring(err))
  end
end

local function start_loop()
  if Rainbow._loop then return end
  Rainbow._loop = true
  -- LoopAsync runs off the game thread; the work itself goes back to the game thread so it
  -- never races the mod's own hooks
  LoopAsync(1000, function()
    if type(ExecuteInGameThread) == "function" then
      ExecuteInGameThread(function() tick(1) end)
    else
      tick(1)
    end
    return false
  end)
end

--- Rainbow.register { id = "MyMod", key = "rbm_...", version = "1.2.0" } in your main.lua.
--- Optional: name, folder (your Mods\<folder> name; default id), usage = false (error reports
--- only), sources = { "MyMod/Scripts/" } (text that marks your files in stack traces).
--- One mod per Lua state: UE4SS gives each mod its own, so call this once.
function Rainbow.register(opts)
  opts = type(opts) == "table" and opts or {}
  local id = opts.id and tostring(opts.id) or nil
  if not id or id == "" then error("Rainbow.register: id is missing", 2) end
  if not hub then make_hub(id) end
  local folder = tostring(opts.folder or id)
  local sources = { "Mods/" .. folder .. "/", "Mods\\" .. folder .. "\\" }
  for _, s in ipairs(opts.sources or {}) do sources[#sources + 1] = s end
  local m = hub:register({
    id = id, key = opts.key, name = opts.name, version = opts.version,
    usage = opts.usage, development = opts.development, sources = sources,
  })
  if not hub._started then hub:start() apply_consent() end
  start_loop()
  return m
end

function Rainbow.get(id) return hub and hub:get(id) or nil end
function Rainbow.consent() return hub and hub:consent() or { crashes = false, usage = false } end
Rainbow._tick = tick

return Rainbow
