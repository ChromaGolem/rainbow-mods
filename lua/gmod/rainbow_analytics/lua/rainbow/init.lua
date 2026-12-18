--[[
Rainbow Analytics for Garry's Mod: error reports for addon authors.

A library addon. On its own it sends nothing. When an addon that lists it as a required item
registers, Lua errors that come from that addon's files (and only that addon's) are reported to
its author, with the stack, the realm, the gamemode and map, the game version and the server's
mounted Workshop addons.

Only the server sends. Client errors from a registered addon travel to the server over the
game's own networking and are reported from there, so players' machines never contact Rainbow.
The server owner sees one console notice on first start and can turn it off with
`rainbow_enabled 0`.

For addon authors (a shared file, e.g. lua/autorun/myaddon_rainbow.lua):

  hook.Add("RainbowReady", "myaddon", function(Rainbow)
      MYADDON.rainbow = Rainbow.Register({ id = "myaddon", key = "rbm_...", workshop_id = "1234567890" })
  end)

  MYADDON.rainbow:Event("tool:used", 1)          -- optional usage events (guard for nil if Rainbow is optional)

Guide: https://rainbowanalytics.gg/guides/gmod-quick-start
Source: lua/gmod in https://github.com/ChromaGolem/rainbow-mods (MIT)
]]

if Rainbow and Rainbow._loaded then return Rainbow end

local VERSION = "0.2.0"
local REALM = SERVER and "server" or "client"
local DIR = "rainbow"
local NET_CLIENT_ERROR = "rainbow_client_error"
local MAX_CLIENT_FORWARDS = 20         -- per client per map
local MAX_CLIENT_REPORTS_PER_MINUTE = 10 -- per player, on the server

if SERVER then
  AddCSLuaFile()
  AddCSLuaFile("rainbow/core.lua")
  util.AddNetworkString(NET_CLIENT_ERROR)
end

local Core = include("rainbow/core.lua")

local function log(level, message)
  if level == "verbose" then return end
  MsgC(level == "warning" and Color(255, 190, 80) or Color(170, 140, 255), message, "\n")
end

-- ─── What the core needs from Garry's Mod (server) ─────────

local store = {
  read = function(name) return file.Read(DIR .. "/" .. name, "DATA") end,
  write = function(name, text)
    if not file.IsDir(DIR, "DATA") then file.CreateDir(DIR) end
    file.Write(DIR .. "/" .. name, text)
  end,
}

-- HTTP can't be used before the first tick
local http_ready = false

local function post(url, body, done)
  if not http_ready then return done(-1, "", {}) end
  local ok = HTTP({
    url = url,
    method = "POST",
    body = body,
    type = "application/json",
    success = function(code, text, headers) done(tonumber(code) or 0, text, headers) end,
    failed = function(reason) done(0, tostring(reason or ""), {}) end,
  })
  if ok == false then done(0, "HTTP refused the request", {}) end
end

local function platform()
  if system.IsWindows() then return "windows" end
  if system.IsOSX() then return "mac_osx" end
  if system.IsLinux() then return "linux" end
  return "unknown"
end

local function read_device()
  local p = platform()
  return { platform = p, os_version = p .. " 0.0.0", device = game.IsDedicated and game.IsDedicated() and "dedicated server" or "listen server",
    manufacturer = "unknown", engine_version = "source " .. tostring(VERSIONSTR or "0") }
end

local function gmod_version() return tostring(VERSIONSTR or "") end

-- Mounted Workshop addons by Workshop id (their last update time as the version), plus the
-- gamemode, which an addon's errors often depend on
local function loaded_mods()
  local list = {}
  for _, a in ipairs(engine.GetAddons() or {}) do
    if a.mounted and a.wsid and tostring(a.wsid) ~= "0" then
      list[#list + 1] = { id = tostring(a.wsid), version = tostring(a.updated or a.timeadded or "0") }
    end
  end
  local gm = engine.ActiveGamemode and engine.ActiveGamemode()
  if gm and gm ~= "" then list[#list + 1] = { id = "gamemode:" .. gm, version = "0" } end
  return list
end

local function mounted_workshop_ids()
  local ids = {}
  for _, a in ipairs(engine.GetAddons() or {}) do
    if a.mounted and a.wsid then ids[tostring(a.wsid)] = true end
  end
  return ids
end

local function settings()
  local text = file.Read(DIR .. "/settings.json", "DATA")
  local t = text and util.JSONToTable(text) or {}
  return type(t) == "table" and t or {}
end

local dev_machine = file.Exists(DIR .. "/development-machine.txt", "DATA")

-- The server's hub sends; the client's only knows the registered addons, to attribute client
-- errors before forwarding them
local hub = Core.new_hub({
  sdk_version = "rainbow-gmod " .. VERSION,
  loader = "gmod",
  host_game = "garrys-mod",
  -- "notice" (the Workshop default). A server can set { "mode": "ask" } in data/rainbow/settings.json
  mode = settings().mode == "ask" and "ask" or "notice",
  server = settings().server,
  store = store,
  post = post,
  now = os.time,
  log = log,
  device = read_device,
  mods = loaded_mods,
  host_game_version = gmod_version,
  loader_version = gmod_version,
  sha256_hex = util.SHA256,
  -- The author's own copy: an addon whose Workshop item isn't mounted runs from addons/ on disk
  development = function(m)
    if dev_machine then return true end
    if m.workshop_id then return not mounted_workshop_ids()[m.workshop_id] end
    return false
  end,
})

-- GLua style names on the handle Register returns, next to the core's lowercase ones
local Mod = Core.Mod
Mod.Event, Mod.Design, Mod.Track, Mod.Progression = Mod.event, Mod.design, Mod.track, Mod.progression
Mod.Error, Mod.Breadcrumb, Mod.Guard, Mod.PCall, Mod.SetFields, Mod.IsEnabled = Mod.error, Mod.breadcrumb, Mod.guard, Mod.pcall, Mod.set_fields, Mod.enabled

-- ─── The API addons use ────────────────────────────────────

Rainbow = Rainbow or {}
Rainbow._loaded = true
Rainbow.VERSION = VERSION
Rainbow.hub = hub
Rainbow.Core = Core
Rainbow.REALM = REALM

local by_workshop_id = {}

--- Rainbow.Register({ id = "myaddon", key = "rbm_..." }) from a shared file.
--- Optional: name, version, workshop_id (your item's id: errors Garry's Mod pins on your item
--- are yours for sure), sources = { "lua/entities/myaddon_" } (more paths that mark your files;
--- "lua/<id>/" and "addons/<id>/" are always included), usage = false (errors only).
function Rainbow.Register(opts)
  opts = type(opts) == "table" and opts or {}
  local id = opts.id and tostring(opts.id) or nil
  if not id or id == "" then error("Rainbow.Register: id is missing", 2) end
  local sources = { "lua/" .. id .. "/", "addons/" .. id .. "/", "gamemodes/" .. id .. "/" }
  for _, s in ipairs(opts.sources or {}) do sources[#sources + 1] = s end
  local m = hub:register({
    id = id, key = opts.key, name = opts.name, version = opts.version, workshop_id = opts.workshop_id,
    usage = opts.usage, development = opts.development, sources = sources,
  })
  if m.workshop_id then by_workshop_id[m.workshop_id] = m end
  return m
end
Rainbow.register = Rainbow.Register

function Rainbow.Get(id) return hub:get(id) end
function Rainbow.Consent() return hub:consent() end
Rainbow.get, Rainbow.consent = Rainbow.Get, Rainbow.Consent

-- ─── Errors ────────────────────────────────────────────────

local function stack_text(stack)
  if type(stack) ~= "table" then return tostring(stack or "") end
  local lines = { "stack traceback:" }
  for i, frame in ipairs(stack) do
    if type(frame) == "table" then
      local where = tostring(frame.File or frame.short_src or frame.source or "?")
      local line = tonumber(frame.Line or frame.currentline) or 0
      local fn = tostring(frame.Function or frame.name or "?")
      lines[#lines + 1] = string.format("  %d. %s - %s:%d", i, fn, where, line)
    else
      lines[#lines + 1] = "  " .. tostring(frame)
    end
  end
  return table.concat(lines, "\n")
end

local function context_fields(realm)
  local fields = { realm = realm or REALM }
  pcall(function()
    fields.gamemode = engine.ActiveGamemode()
    fields.map = game.GetMap()
    fields.singleplayer = game.SinglePlayer()
    fields.players = #player.GetAll()
    fields.branch = tostring(BRANCH or "")
  end)
  return fields
end

-- The registered addon an error belongs to: the one Garry's Mod pins it on, else the first
-- whose files are in the stack
local function owner(message, text, wsid)
  if wsid and by_workshop_id[tostring(wsid)] then return by_workshop_id[tostring(wsid)] end
  return hub:blame(tostring(message) .. "\n" .. text)[1]
end

if SERVER then
  hook.Add("OnLuaError", "RainbowAnalytics", function(err, realm, stack, name, wsid)
    local text = stack_text(stack)
    local mod = owner(err, text, wsid)
    if mod then pcall(hub.report_error, hub, tostring(err), text, { mod = mod, realm = "server", fields = context_fields("server") }) end
  end)

  -- Client errors forwarded by players' games: rate limited per player, and only for addons
  -- registered on this server
  local per_player = {}
  net.Receive(NET_CLIENT_ERROR, function(_, ply)
    local id = IsValid(ply) and ply:EntIndex() or 0
    local minute = math.floor(os.time() / 60)
    local slot = per_player[id]
    if not slot or slot.minute ~= minute then slot = { minute = minute, count = 0 } per_player[id] = slot end
    slot.count = slot.count + 1
    if slot.count > MAX_CLIENT_REPORTS_PER_MINUTE then return end
    local mod_id, message, text = net.ReadString(), net.ReadString(), net.ReadString()
    local mod = hub:get(mod_id)
    if not mod then return end
    pcall(hub.report_error, hub, message, text, { mod = mod, realm = "client", fields = context_fields("client") })
  end)
end

if CLIENT then
  local forwarded, seen = 0, {}
  hook.Add("OnLuaError", "RainbowAnalytics", function(err, realm, stack, name, wsid)
    if forwarded >= MAX_CLIENT_FORWARDS then return end
    local text = stack_text(stack)
    local mod = owner(err, text, wsid)
    if not mod then return end
    local key = mod.id .. "\n" .. tostring(err)
    if seen[key] then return end
    seen[key] = true
    forwarded = forwarded + 1
    pcall(function()
      net.Start(NET_CLIENT_ERROR)
      net.WriteString(mod.id)
      net.WriteString(string.sub(Core.scrub(tostring(err)), 1, 2000))
      net.WriteString(string.sub(Core.scrub(text), 1, 6000))
      net.SendToServer()
    end)
  end)
end

-- ─── Switches (server) ─────────────────────────────────────

local function status_text()
  local c = hub:consent()
  local d = hub:describe()
  return string.format("[Rainbow] error reports %s, usage events %s, development data %s. Addons using Rainbow: %s",
    c.crashes and "on" or "off", c.usage and "on" or "off", dev_machine and "yes" or "no",
    #d.mods > 0 and table.concat(d.mods, ", ") or "none")
end

if SERVER then
  -- In ask mode the default is 0, so turning it on is the owner's own yes
  local enabled = CreateConVar("rainbow_enabled", hub.mode == "ask" and "0" or "1", FCVAR_ARCHIVE, "1: addons that use Rainbow Analytics send their errors to their authors. 0: nothing is sent.", 0, 1)
  local usage = CreateConVar("rainbow_usage", "1", FCVAR_ARCHIVE, "1: those addons may also send usage events. 0: errors only.", 0, 1)
  local dev = CreateConVar("rainbow_dev", dev_machine and "1" or "0", FCVAR_ARCHIVE, "1: this is an addon author's machine; send to Development data.", 0, 1)

  local function apply()
    local on = enabled:GetBool()
    if hub.mode == "ask" and hub.state.crashes == nil and not on then return end
    hub:set_consent(on, on and usage:GetBool())
  end

  cvars.AddChangeCallback("rainbow_enabled", function(_, _, new)
    hub:set_consent(new == "1", new == "1" and usage:GetBool())
    hub:mark_notice_shown()
    print(status_text())
  end, "RainbowAnalytics")
  cvars.AddChangeCallback("rainbow_usage", function(_, _, new)
    if hub:consent().crashes then hub:set_consent(nil, new == "1") end
    print(status_text())
  end, "RainbowAnalytics")
  cvars.AddChangeCallback("rainbow_dev", function(_, _, new)
    dev_machine = new == "1"
    if not file.IsDir(DIR, "DATA") then file.CreateDir(DIR) end
    if dev_machine then file.Write(DIR .. "/development-machine.txt", "Events from this computer go to Development data.\n")
    else file.Delete(DIR .. "/development-machine.txt") end
    print(status_text())
  end, "RainbowAnalytics")
  concommand.Add("rainbow_status", function(ply)
    if IsValid(ply) and not ply:IsSuperAdmin() then return end
    print(status_text())
  end)

  Rainbow._apply_convars = apply
end

-- ─── Start ─────────────────────────────────────────────────

if SERVER then
  hub:start()
  if Rainbow._apply_convars then Rainbow._apply_convars() end

  local last = SysTime()
  hook.Add("Think", "RainbowAnalytics", function()
    http_ready = true
    local now = SysTime()
    local dt = now - last
    last = now
    local ok, e = pcall(hub.tick, hub, dt)
    if not ok and not Rainbow._warned then
      Rainbow._warned = true
      log("warning", "[Rainbow] " .. tostring(e))
    end
  end)

  hook.Add("ShutDown", "RainbowAnalytics", function() pcall(hub.shutdown, hub) end)

  -- Server owners read the console: one notice once addons have registered
  hook.Add("InitPostEntity", "RainbowAnalytics", function()
    local names = table.concat(hub:describe().mods, ", ")
    if names == "" then return end
    if hub:needs_answer() then
      log("info", "[Rainbow] Addons on this server would like to send anonymous error reports to their authors: "
        .. names .. ". Set rainbow_enabled 1 to allow it; nothing is sent until then.")
    elseif hub:needs_notice() then
      log("info", "[Rainbow] Addons on this server send anonymous error reports to their authors: "
        .. names .. ". Set rainbow_enabled 0 to turn this off.")
      hub:mark_notice_shown()
    end
  end)
end

-- Addons register in RainbowReady, which runs once every addon's autorun files have loaded,
-- whatever order they mounted in
hook.Add("Initialize", "RainbowAnalytics", function()
  hook.Run("RainbowReady", Rainbow)
end)

return Rainbow
