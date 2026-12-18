--[[
Rainbow Analytics for Cyber Engine Tweaks (Cyberpunk 2077): error reports for mod authors.

A library mod. On its own it sends nothing. When a CET mod registers with it, Lua errors in that
mod's guarded callbacks are reported to its author with the stack trace and the game, CET and
Codeware versions. Nothing at all is sent until the player says yes in the CET overlay (or in
Settings > Mods with Native Settings UI). Sending needs Red Http Client (RED4ext plugin); without
it, reports stay in this folder.

For mod authors, in your init.lua:

  local update = function(dt) ... end            -- your code, as today

  registerForEvent("onInit", function()
    local Rainbow = GetMod("RainbowAnalytics")
    if Rainbow then
      local rb = Rainbow.register { id = "MyMod", key = "rbm_...", version = "1.2.0" }
      update = rb:guard(update)                    -- errors in it now reach you, and still show in CET's log
      Observe("PlayerPuppet", "OnGameAttached", rb:guard(function(self) ... end))
    end
  end)
  registerForEvent("onUpdate", function(dt) update(dt) end)

Guide: https://rainbowanalytics.gg/guides/cet-quick-start
Source: lua/cet in https://github.com/ChromaGolem/rainbow-mods (MIT)
]]

local VERSION = "0.2.0"
local Core = require("rainbow_core")

local Rainbow = { VERSION = VERSION, Core = Core }

local function log(level, message)
  if level == "verbose" then return end
  print(message)
  if spdlog and spdlog.info then pcall(level == "warning" and spdlog.warning or spdlog.info, message) end
end

-- ─── What the core needs from CET ──────────────────────────

local function read_file(name)
  local f = io.open(name, "r")
  if not f then return nil end
  local text = f:read("*a")
  f:close()
  return text
end

local function write_file(name, text)
  local f = assert(io.open(name, "w"))
  f:write(text)
  f:close()
end

local store = {
  read = function(name) return read_file("rainbow-" .. name) end,
  write = function(name, text) write_file("rainbow-" .. name, text) end,
}

-- Red Http Client: one request at a time, answered through a Codeware proxy
local http = { queue = {}, busy = false, listener = nil, available = false }

local function http_available()
  return type(AsyncHttpClient) ~= "nil" and type(HttpCallback) ~= "nil" and type(HttpHeader) ~= "nil" and type(NewProxy) == "function"
end

local function http_next()
  if http.busy or #http.queue == 0 then return end
  local r = table.remove(http.queue, 1)
  http.busy = true
  http.current = r
  local ok, err = pcall(function()
    local callback = HttpCallback.Create(http.listener:Target(), http.listener:Function("OnRainbowResponse"))
    AsyncHttpClient.Post(callback, r.url, r.body, { HttpHeader.Create("Content-Type", "application/json") })
  end)
  if not ok then
    http.busy, http.current = false, nil
    r.done(0, tostring(err), {})
  end
end

local function on_response(response)
  local r = http.current
  http.busy, http.current = false, nil
  if not r then return end
  local code, text, headers = 0, "", {}
  if response then
    pcall(function()
      code = response:GetStatusCode()
      text = response:GetText()
      if response:HasHeader("Retry-After") then headers["Retry-After"] = response:GetHeader("Retry-After") end
    end)
  end
  r.done(tonumber(code) or 0, text, headers)
  http_next()
end

local function post(url, body, done)
  if not http.available then return done(-2, "", {}) end
  http.queue[#http.queue + 1] = { url = url, body = body, done = done }
  http_next()
end

local function game_version()
  local ok, v = pcall(function() return Game.GetSystemRequestsHandler():GetGameVersion() end)
  return ok and v and tostring(v) or nil
end

local function cet_version()
  local ok, v = pcall(GetVersion)
  if not ok or not v then return nil end
  return (tostring(v):gsub("^v", ""))
end

local function codeware_version()
  local ok, v = pcall(function() return Codeware.Version() end)
  return ok and v and tostring(v) or nil
end

-- CET can't list other mods, so the list is the frameworks plus every mod using Rainbow
local function loaded_mods()
  local list = { { id = "CyberEngineTweaks", version = cet_version() or "0" } }
  local cw = codeware_version()
  if cw then list[#list + 1] = { id = "Codeware", version = cw } end
  if http.available then list[#list + 1] = { id = "RedHttpClient", version = "0" } end
  return list
end

-- CET can't delete files, so the switch is the file's first word
local dev_machine = (read_file("rainbow-development-machine.txt") or ""):match("^yes") ~= nil

local function settings()
  local text = read_file("settings.json")
  local ok, t = pcall(Core.json.decode, text or "{}")
  return ok and type(t) == "table" and t or {}
end

-- Cyberpunk mods live on Nexus Mods, so this library asks before sending anything
local hub = Core.new_hub({
  sdk_version = "rainbow-cet " .. VERSION,
  loader = "cet",
  host_game = "cyberpunk-2077",
  mode = settings().mode == "notice" and "notice" or "ask",
  server = settings().server,
  store = store,
  post = post,
  now = os.time,
  log = log,
  device = function()
    return { platform = "windows", os_version = "windows 0.0.0", device = "unknown", manufacturer = "unknown",
      engine_version = "redengine " .. (game_version() or "0") }
  end,
  mods = loaded_mods,
  host_game_version = game_version,
  loader_version = cet_version,
  development = function() return dev_machine end,
})

Rainbow.hub = hub

--- Rainbow.register { id = "MyMod", key = "rbm_...", version = "1.2.0" } in your onInit.
--- Optional: name, usage = false (error reports only), sources = { "MyMod\\" } (text that marks
--- your files in stack traces; default your id).
function Rainbow.register(opts)
  opts = type(opts) == "table" and opts or {}
  local id = opts.id and tostring(opts.id) or nil
  if not id or id == "" then error("Rainbow.register: id is missing", 2) end
  local sources = { "mods\\" .. id .. "\\", "mods/" .. id .. "/" }
  for _, s in ipairs(opts.sources or {}) do sources[#sources + 1] = s end
  return hub:register({
    id = id, key = opts.key, name = opts.name, version = opts.version,
    usage = opts.usage, development = opts.development, sources = sources,
  })
end

function Rainbow.get(id) return hub:get(id) end
function Rainbow.consent() return hub:consent() end

local function context_fields()
  local fields = {}
  pcall(function()
    local player = Game.GetPlayer()
    fields.in_game = player ~= nil
  end)
  return fields
end

-- Errors from guarded functions carry a few facts about the game
local base_report = hub.report_error
function hub:report_error(message, traceback, opts)
  opts = opts or {}
  opts.fields = opts.fields or context_fields()
  return base_report(self, message, traceback, opts)
end

local function set_dev(on)
  write_file("rainbow-development-machine.txt", on and "yes: events from this computer go to Development data.\n" or "no\n")
  dev_machine = on
end

-- ─── Asking the player ─────────────────────────────────────

local overlay_open = false
local window_open = false

local function draw_window()
  if not window_open or not overlay_open then return end
  local d = hub:describe()
  local c = hub:consent()
  ImGui.SetNextWindowSize(460, 0, ImGuiCond.FirstUseEver)
  local visible
  window_open, visible = ImGui.Begin("Rainbow Analytics", window_open)
  if visible then
    ImGui.TextWrapped((#d.mods > 0) and ("Mods using Rainbow: " .. table.concat(d.mods, ", ")) or "No installed mod uses Rainbow, so nothing is sent.")
    ImGui.Separator()
    ImGui.TextWrapped(d.sent)
    ImGui.TextWrapped(d.never)
    local held = hub:held_reports()
    if #held > 0 then ImGui.TextWrapped(string.format("%d error report%s waiting in this folder.", #held, #held == 1 and "" or "s")) end
    if not http.available then ImGui.TextWrapped("Red Http Client isn't installed, so reports can't be sent yet and stay in this folder.") end
    ImGui.Separator()
    if hub:needs_answer() then
      if ImGui.Button("Send error reports and usage") then hub:set_consent(true, true) end
      ImGui.SameLine()
      if ImGui.Button("Error reports only") then hub:set_consent(true, false) end
      ImGui.SameLine()
      if ImGui.Button("Send nothing") then hub:set_consent(false, false) end
    else
      local crashes, changed = ImGui.Checkbox("Send error reports to mod authors", c.crashes)
      if changed then hub:set_consent(crashes, crashes and c.usage or false) hub:mark_notice_shown() end
      local usage, changed2 = ImGui.Checkbox("Send usage events too", c.usage)
      if changed2 then if usage then hub:set_consent(true, true) else hub:set_consent(nil, false) end end
    end
    local dev, changed3 = ImGui.Checkbox("I make mods (send to Development data)", dev_machine)
    if changed3 then set_dev(dev) end
  end
  ImGui.End()
end

-- Native Settings UI, when installed: Settings > Mods > Rainbow Analytics
local function add_native_settings()
  local ns = GetMod("nativeSettings")
  if not ns or not ns.addTab then return end
  pcall(function()
    ns.addTab("/rainbow", "Rainbow Analytics")
    ns.addSubcategory("/rainbow/reports", "Error reports for mod authors")
    ns.addSwitch("/rainbow/reports", "Send error reports", "Mods that use Rainbow report their own Lua errors to their authors. Nothing personal is sent.",
      hub:consent().crashes, false, function(on) hub:set_consent(on, on and hub:consent().usage or false) hub:mark_notice_shown() end)
    ns.addSwitch("/rainbow/reports", "Send usage events", "Gameplay events the mods choose to send, like settings used.",
      hub:consent().usage, false, function(on) if on then hub:set_consent(true, true) else hub:set_consent(nil, false) end end)
  end)
end

-- ─── CET events ────────────────────────────────────────────

registerForEvent("onInit", function()
  http.available = http_available()
  if http.available then
    local ok = pcall(function()
      http.listener = NewProxy({
        OnRainbowResponse = { args = { "handle:HttpResponse" }, callback = function(response) on_response(response) end },
      })
    end)
    http.available = ok and http.listener ~= nil
  end
  hub:start()
  add_native_settings()
end)

registerForEvent("onUpdate", function(dt)
  local ok, err = pcall(hub.tick, hub, dt)
  if not ok and not Rainbow._warned then
    Rainbow._warned = true
    log("warning", "[Rainbow] " .. tostring(err))
  end
end)

registerForEvent("onOverlayOpen", function()
  overlay_open = true
  if hub:needs_answer() or hub:needs_notice() then window_open = true end
  if hub:needs_notice() then hub:mark_notice_shown() end
end)

registerForEvent("onOverlayClose", function() overlay_open = false end)

registerForEvent("onDraw", function() pcall(draw_window) end)

registerForEvent("onShutdown", function() pcall(hub.shutdown, hub) end)

--- Opens Rainbow's window the next time the overlay is open (for a button in your own UI)
function Rainbow.show_settings() window_open = true end

return Rainbow
