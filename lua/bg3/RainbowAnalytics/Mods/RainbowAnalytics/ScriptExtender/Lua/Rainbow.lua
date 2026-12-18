--[[
Rainbow Analytics for Baldur's Gate 3 (Norbyte's Script Extender): error reports for mod authors.

A library mod. On its own it sends nothing. When a Script Extender mod registers with it, Lua
errors in that mod's guarded functions reach its author with the stack trace, the game and
Script Extender versions and the load order. Players see a one-time notice before anything is
sent and can switch it off there, with `!rainbow off` in the Script Extender console, or in
%LOCALAPPDATA%\Larian Studios\Baldur's Gate 3\Script Extender\RainbowAnalytics\settings.json.

Script Extender's Lua can't make web requests, so this writes each batch to a file and Rainbow's
small helper (bin\NativeMods\RainbowAnalytics.dll, loaded by Native Mod Loader) sends it. Without
the helper, reports wait in that folder (a bounded queue) until it's installed.

For mod authors: list Rainbow Analytics as a dependency in your meta.lsx, then in
BootstrapServer.lua and/or BootstrapClient.lua:

  local Rainbow = Mods.RainbowAnalytics and Mods.RainbowAnalytics.Rainbow
  local rb = Rainbow and Rainbow.register { id = "MyMod", key = "rbm_...", uuid = "<your meta.lsx UUID>" }
  local function guard(fn) return rb and rb:guard(fn) or fn end

  Ext.Osiris.RegisterListener("LevelGameplayStarted", 2, "after", guard(function(level, editor) ... end))
  Ext.Events.SessionLoaded:Subscribe(guard(function() ... end))

Guide: https://rainbowanalytics.gg/guides/bg3-quick-start
Source: lua/bg3 in https://github.com/ChromaGolem/rainbow-mods (MIT)
]]

local VERSION = "0.2.0"
local Core = Ext.Require("rainbow_core.lua")

local Rainbow = { VERSION = VERSION, Core = Core }
local CONTEXT = (Ext.IsServer and Ext.IsServer()) and "server" or "client"
local FOLDER = "RainbowAnalytics/"

local function log(level, message)
  if level == "verbose" then return end
  if level == "warning" and Ext.Log and Ext.Log.PrintWarning then
    pcall(Ext.Log.PrintWarning, message)
  else
    pcall(Ext.Utils.Print, message)
  end
end

-- ─── Files: everything lives in Script Extender\RainbowAnalytics ─────

local function read(name)
  local ok, text = pcall(Ext.IO.LoadFile, FOLDER .. name)
  if ok and type(text) == "string" then return text end
  return nil
end

local function write(name, text)
  return Ext.IO.SaveFile(FOLDER .. name, text)
end

local function now()
  local ok, t = pcall(Ext.Timer.ClockEpoch)
  return ok and tonumber(t) or 0
end

local function settings()
  local ok, t = pcall(Core.json.decode, read("settings.json") or "{}")
  return ok and type(t) == "table" and t or {}
end

local function save_settings(t)
  pcall(write, "settings.json", Core.json.encode(t))
end

-- The server and client contexts each keep their own queue; the install id, the player's choice
-- and the notice are shared through settings.json.
local store = {
  read = function(name) return read(CONTEXT .. "-" .. name) end,
  write = function(name, text) write(CONTEXT .. "-" .. name, text) end,
}

-- One request file per context; the helper sends whatever it finds in relay\
local relay = Core.file_relay({
  channel = "bg3-" .. CONTEXT,
  read = function(name) return read("relay/" .. name) end,
  write = function(name, text) assert(write("relay/" .. name, text), "couldn't write " .. name) end,
  now = now,
  timeout = 30,
})

-- Nothing leaves this machine before the player has seen the notice (or with sending off)
local function post(url, body, done)
  local s = settings()
  if not s.notice_shown or s.crash_reports == false then return done(0, "waiting for the notice", {}) end
  relay.post(url, body, done)
end

-- ─── What the core needs from the game ─────────────────────

local function version_string(v)
  if type(v) == "table" then
    return string.format("%d.%d.%d.%d", tonumber(v[1]) or 0, tonumber(v[2]) or 0, tonumber(v[3]) or 0, tonumber(v[4]) or 0)
  end
  return v and tostring(v) or nil
end

local function game_version()
  local ok, v = pcall(Ext.Utils.GameVersion)
  return ok and v and tostring(v) or nil
end

local function se_version()
  local ok, v = pcall(Ext.Utils.Version)
  return ok and v and tostring(v) or nil
end

-- Larian's own modules are in every load order; they'd only add noise
local BASE_MODULES = {
  Gustav = true, GustavDev = true, GustavX = true, Shared = true, SharedDev = true, Honour = true, HonourX = true,
  MainUI = true, ModBrowser = true, FW3 = true, Engine = true, Game = true, DiceSet_01 = true, DiceSet_02 = true,
  DiceSet_03 = true, DiceSet_04 = true, DiceSet_06 = true, PhotoMode = true, CrossplayUI = true,
}

local function loaded_mods()
  local list = { { id = "ScriptExtender", version = se_version() or "0" } }
  pcall(function()
    for _, uuid in ipairs(Ext.Mod.GetLoadOrder()) do
      local mod = Ext.Mod.GetMod(uuid)
      local info = mod and mod.Info
      if info and not BASE_MODULES[info.Name] and info.Author ~= "LS" and info.Author ~= "Larian Studios" then
        list[#list + 1] = { id = tostring(info.Name), version = version_string(info.ModVersion) or "0" }
      end
    end
  end)
  return list
end

local function development()
  local s = settings()
  return s.development == true
end

local function install_id(new_uuid)
  local s = settings()
  if type(s.install_id) ~= "string" or s.install_id == "" then
    s.install_id = new_uuid()
    save_settings(s)
  end
  return s.install_id
end

local hub = Core.new_hub({
  sdk_version = "rainbow-bg3 " .. VERSION,
  loader = "bg3se",
  host_game = "baldurs-gate-3",
  -- Crash reports on, after a one-time notice; the player can turn them off any time
  mode = "notice",
  server = settings().server,
  store = store,
  post = post,
  now = now,
  log = log,
  entropy = function()
    return tostring(Ext.Timer.MonotonicTime()) .. "|" .. tostring(Ext.Timer.ClockEpoch()) .. "|" .. CONTEXT
  end,
  device = function()
    return { platform = "windows", os_version = "windows 0.0.0", device = "unknown", manufacturer = "unknown",
      engine_version = "divinity " .. (game_version() or "0") }
  end,
  mods = loaded_mods,
  host_game_version = game_version,
  loader_version = se_version,
  development = function() return development() end,
  install_id = install_id,
  -- The client context runs on every machine and sends the sessions; the server context (the
  -- host) only sends what its mods report
  sessions = CONTEXT == "client",
})

Rainbow.hub = hub
Rainbow.relay = relay
relay.token = hub:new_uuid()
Rainbow.context = CONTEXT

-- The player's choice, shared by both contexts
local applied
local function apply_settings()
  local s = settings()
  local signature = tostring(s.crash_reports) .. tostring(s.usage) .. tostring(s.notice_shown)
  if signature == applied then return end
  applied = signature
  if s.crash_reports == false then
    if hub:consent().crashes then hub:set_consent(false, false) end
  else
    if not hub:consent().crashes then hub:set_consent(true, s.usage ~= false) end
    if s.usage == false and hub:consent().usage then hub:set_consent(nil, false) end
    if s.usage ~= false and not hub:consent().usage then hub:set_consent(nil, true) end
  end
  if s.notice_shown then
    hub.state.notice_shown = true
    hub:retry_now()
  end
end

function Rainbow.set_sending(crash_reports, usage)
  local s = settings()
  if crash_reports ~= nil then s.crash_reports = crash_reports and true or false end
  if usage ~= nil then s.usage = usage and true or false end
  if s.crash_reports == false then s.usage = false end
  s.notice_shown = true
  save_settings(s)
  apply_settings()
end

--- Rainbow.register { id = "MyMod", key = "rbm_...", uuid = "<meta.lsx UUID>" }
--- uuid (recommended) lets Rainbow read your mod's name, version and folder from the game.
--- Optional: name, version ("1.2.0"), folder (your Mods\<folder> name), usage = false (error
--- reports only), sources = { "MyMod/" } (text that marks your files in stack traces).
function Rainbow.register(opts)
  opts = type(opts) == "table" and opts or {}
  local id = opts.id and tostring(opts.id) or nil
  if not id or id == "" then error("Rainbow.register: id is missing", 2) end
  local name, version, folder = opts.name, opts.version, opts.folder
  if opts.uuid then
    pcall(function()
      local info = Ext.Mod.GetMod(opts.uuid).Info
      name = name or info.Name
      version = version or version_string(info.ModVersion)
      folder = folder or info.Directory
    end)
  end
  folder = tostring(folder or id)
  -- Script Extender names chunks "<folder>/<file>.lua", dropping a trailing _<uuid> from the folder
  if #folder > 37 then folder = folder:sub(1, #folder - 37) end
  local sources = { '"' .. folder .. "/" }
  for _, s in ipairs(opts.sources or {}) do sources[#sources + 1] = s end
  return hub:register({
    id = id, key = opts.key, name = name, version = version,
    usage = opts.usage, development = opts.development, sources = sources,
  })
end

function Rainbow.get(id) return hub:get(id) end
function Rainbow.consent() return hub:consent() end

-- ─── The one-time notice (client context) ─────────────────

local window
local function close_window()
  if window then
    pcall(function() window.Open = false end)
    pcall(function() window:Destroy() end)
    window = nil
  end
end

function Rainbow.show_notice()
  if CONTEXT ~= "client" or window or not (Ext.IMGUI and Ext.IMGUI.NewWindow) then return false end
  local d = hub:describe()
  local ok = pcall(function()
    window = Ext.IMGUI.NewWindow("Rainbow Analytics")
    window.Closeable = true
    window:AddText((#d.mods > 0) and ("Mods using Rainbow to send their authors error reports: " .. table.concat(d.mods, ", ")) or "No installed mod uses Rainbow, so nothing is sent.")
    window:AddSeparator()
    window:AddText(d.sent)
    window:AddText(d.never)
    window:AddText("Change this any time: !rainbow on / !rainbow off in the Script Extender console.")
    if not relay:working() and (relay.timed_out or 0) > 0 then
      window:AddText("Rainbow's helper isn't answering. Install Native Mod Loader, then Rainbow Analytics' NativeMods file, to send reports.")
    end
    window:AddSeparator()
    local okay = window:AddButton("OK, send error reports")
    okay.OnClick = function() Rainbow.set_sending(true, nil) close_window() end
    local off = window:AddButton("Turn them off")
    off.SameLine = true
    off.OnClick = function() Rainbow.set_sending(false, false) close_window() end
    local usage = window:AddCheckbox("Also send gameplay events the mods choose", hub:consent().usage)
    usage.OnChange = function(_, value) Rainbow.set_sending(nil, value) end
    window.OnClose = function() Rainbow.set_sending(nil, nil) window = nil end
  end)
  return ok
end

local function maybe_show_notice()
  if CONTEXT ~= "client" or #hub.order == 0 then return end
  local s = settings()
  if s.notice_shown or s.crash_reports == false then return end
  Rainbow.show_notice()
end

-- ─── Console: !rainbow ────────────────────────────────────

local function console(_, what, value)
  what = tostring(what or "status"):lower()
  if what == "on" then Rainbow.set_sending(true, nil)
  elseif what == "off" then Rainbow.set_sending(false, false)
  elseif what == "usage" then Rainbow.set_sending(nil, value ~= "off")
  elseif what == "dev" then
    local s = settings()
    s.development = value ~= "off"
    save_settings(s)
    log("info", "[Rainbow] events from this computer go to " .. (s.development and "Development" or "Live") .. " data")
    return
  end
  local c = hub:consent()
  local mods = {}
  for _, id in ipairs(hub.order) do mods[#mods + 1] = id end
  log("info", string.format("[Rainbow] %s: error reports %s, usage %s, queued %d, helper %s. Mods: %s",
    CONTEXT, c.crashes and "on" or "off", c.usage and "on" or "off", hub:queued_count(),
    relay:working() and "answering" or ((relay.timed_out or 0) > 0 and "not answering" or "not asked yet"),
    #mods > 0 and table.concat(mods, ", ") or "none"))
end

-- ─── Script Extender events ───────────────────────────────

local last_tick
local since_settings = 0
local started = false

local function start()
  if started then return end
  started = true
  hub:start()
  apply_settings()
end

Ext.Events.SessionLoaded:Subscribe(function()
  start()
  hub:refresh_mods()
  maybe_show_notice()
end)

Ext.Events.Tick:Subscribe(function(e)
  if not started then start() end
  local dt
  pcall(function() dt = e.Time.DeltaTime end)
  if not dt then
    local t = Ext.Timer.MonotonicTime()
    dt = last_tick and (t - last_tick) / 1000 or 0
    last_tick = t
  end
  since_settings = since_settings + dt
  if since_settings >= 5 then
    since_settings = 0
    apply_settings()
  end
  local ok, err = pcall(function()
    relay:poll()
    hub:tick(dt)
  end)
  if not ok and not Rainbow._warned then
    Rainbow._warned = true
    log("warning", "[Rainbow] " .. tostring(err))
  end
end)

pcall(Ext.RegisterConsoleCommand, "rainbow", console)

-- Other mods reach this as Mods.RainbowAnalytics.Rainbow (and Mods.RainbowAnalytics.register)
_G.Rainbow = Rainbow
_G.register = Rainbow.register

return Rainbow
