--- Rainbow Analytics for Steamodded (Balatro)
---
--- A library mod. On its own it sends nothing. When a mod that depends on it registers, crashes
--- caused by that mod (and only that mod) are reported to its author, with the stack trace, the
--- Balatro / Steamodded / Lovely versions and the player's mod list. Players are told once and can
--- switch it off in Mods > Rainbow Analytics > Config.
---
--- For mod authors, in your mod's main file:
---
---   local rb = Rainbow.register { key = "rbm_..." }   -- id, name and version come from your metadata
---   rb:event("config:hard_mode", 1)                     -- optional usage events
---
--- and add "RainbowAnalytics (>=0.1.0)" to "dependencies" in your mod's JSON metadata.
---
--- Guide: https://rainbowanalytics.gg/guides/steamodded-quick-start
--- Source: lua/steamodded in https://github.com/ChromaGolem/rainbow-mods (MIT)

local VERSION = "0.1.0"
local this_mod = SMODS.current_mod
local Core = assert(SMODS.load_file("rainbow_core.lua"))()

local STORE_DIR = "rainbow"
local PLATFORMS = { Windows = "windows", ["OS X"] = "mac_osx", Linux = "linux", Android = "android", iOS = "ios" }

local function log(level, message)
  local send = (level == "warning" and sendWarnMessage) or (level == "error" and sendErrorMessage) or sendInfoMessage
  if type(send) == "function" then pcall(send, message, "RainbowAnalytics") else print(message) end
end

-- ─── What the core needs from Balatro ──────────────────────

local store = {
  read = function(name)
    return love.filesystem.read(STORE_DIR .. "/" .. name)
  end,
  write = function(name, text)
    love.filesystem.createDirectory(STORE_DIR)
    assert(love.filesystem.write(STORE_DIR .. "/" .. name, text))
  end,
}

local https_ok, https = pcall(require, "SMODS.https")
if not https_ok or type(https) ~= "table" or not https.asyncRequest then
  https = nil
  log("warning", "[Rainbow] This Steamodded has no SMODS.https, so reports stay saved on this computer. Update Steamodded to send them.")
end

local function post(url, body, done)
  if not https then return done(-2, "", {}) end
  https.asyncRequest(url, {
    method = "POST",
    headers = { ["Content-Type"] = "application/json" },
    data = body,
  }, function(code, text, headers)
    done(tonumber(code) or 0, text, headers)
  end)
end

local device
local function read_device()
  if device then return device end
  local os_name = love.system and love.system.getOS() or "unknown"
  local platform = PLATFORMS[os_name] or string.lower(os_name)
  local major, minor, revision = love.getVersion()
  device = {
    platform = platform,
    os_version = platform .. " 0.0.0",
    device = "unknown",
    manufacturer = "unknown",
    engine_version = string.format("love %d.%d.%d", major or 0, minor or 0, revision or 0),
  }
  return device
end

local function balatro_version()
  if type(VERSION_STRING) == "string" then return VERSION_STRING end
  if type(rawget(_G, "VERSION")) == "string" then return (rawget(_G, "VERSION"):gsub("%s.*$", "")) end
  local text = love.filesystem.read("version.jkr")
  return text and text:match("[^\n]*") or nil
end

local function steamodded_version()
  if type(MODDED_VERSION) == "string" then return MODDED_VERSION end
  local ok, v = pcall(require, "SMODS.version")
  return ok and type(v) == "string" and v or nil
end

-- Every mod Steamodded loaded (Lovely-only mods included), as public ids and versions
local function loaded_mods()
  local list = {}
  for id, m in pairs(SMODS.Mods or {}) do
    if type(m) == "table" and (m.can_load or m.lovely_only) and not m.disabled then
      list[#list + 1] = { id = id, version = m.version or "0" }
    end
  end
  table.sort(list, function(a, b) return a.id < b.id end)
  return list
end

local settings = {
  mode = (this_mod.config and this_mod.config.mode == "ask") and "ask" or "notice",
  server = this_mod.config and this_mod.config.server,
}

local dev_machine = love.filesystem.getInfo(STORE_DIR .. "/development-machine") ~= nil

local hub = Core.new_hub({
  sdk_version = "rainbow-steamodded " .. VERSION,
  loader = "steamodded",
  host_game = "balatro",
  mode = settings.mode,
  server = settings.server,
  store = store,
  post = post,
  now = os.time,
  log = log,
  device = read_device,
  mods = loaded_mods,
  host_game_version = balatro_version,
  loader_version = steamodded_version,
  development = function() return dev_machine end,
})

-- ─── The API mods use ──────────────────────────────────────

Rainbow = Rainbow or {}
Rainbow.VERSION = VERSION
Rainbow.hub = hub
Rainbow.Core = Core

--- Rainbow.register { key = "rbm_..." } from your mod's main file.
--- Optional: id, name, version (default: your metadata), usage = false (crash reports only),
--- sources = { ... } (extra text that marks your code in stack traces).
function Rainbow.register(opts)
  opts = type(opts) == "table" and opts or {}
  local current = SMODS.current_mod
  local id = opts.id or (current and current.id)
  if not id then error("Rainbow.register: call it from your mod's main file, or pass id = \"YourModId\"", 2) end
  local meta = SMODS.Mods and SMODS.Mods[id]
  local sources = { '[SMODS ' .. id .. ' "' }
  for _, s in ipairs(opts.sources or {}) do sources[#sources + 1] = s end
  return hub:register({
    id = id,
    key = opts.key,
    name = opts.name or (meta and (meta.display_name or meta.name)) or id,
    version = opts.version or (meta and meta.version) or "0",
    usage = opts.usage,
    development = opts.development,
    sources = sources,
  })
end

--- The handle for a mod that already registered (or nil)
function Rainbow.get(id) return hub:get(id) end

--- { mode, crashes, usage, answered } for showing in your own UI
function Rainbow.consent() return hub:consent() end

-- ─── Hooks into the game ───────────────────────────────────

local function set_dev_machine(on)
  love.filesystem.createDirectory(STORE_DIR)
  if on then love.filesystem.write(STORE_DIR .. "/development-machine", "Events from this computer go to Development data.\n")
  else love.filesystem.remove(STORE_DIR .. "/development-machine") end
  dev_machine = on and true or false
end

-- A few facts about the run, added to crash reports (no seeds of saved runs, nothing personal)
local function run_fields()
  local fields = {}
  pcall(function()
    if G and G.STATE and G.STATES then
      for name, value in pairs(G.STATES) do
        if value == G.STATE then fields.game_state = name break end
      end
    end
    local game = G and G.GAME
    if game then
      if game.round_resets and game.round_resets.ante then fields.ante = game.round_resets.ante end
      if game.round then fields.round = game.round end
      if game.stake then fields.stake = game.stake end
      if game.selected_back and game.selected_back.name then fields.deck = tostring(game.selected_back.name) end
      if game.challenge then fields.challenge = tostring(game.challenge) end
    end
  end)
  return fields
end

local in_crash = false
local function on_crash(msg)
  if in_crash then return end
  in_crash = true
  local traceback = debug.traceback("", 3) or ""
  local n = hub:report_error(tostring(msg), traceback, { fatal = true, fields = run_fields() })
  if n > 0 then
    -- Saved already; this send may not finish before the crash screen closes, in which case
    -- it goes the next time the game starts (the server ignores repeats)
    hub:flush(true)
  end
end

local wrapped_errorhandler
local function wrap_errorhandler()
  local current = love.errorhandler or love.errhand
  if not current or current == wrapped_errorhandler then return end
  local previous = current
  wrapped_errorhandler = function(msg, ...)
    pcall(on_crash, msg)
    return previous(msg, ...)
  end
  love.errorhandler = wrapped_errorhandler
end

-- Game state changes and Steamodded's log lines become breadcrumbs
local last_state
local function note_state()
  if not (G and G.STATE and G.STATES) or G.STATE == last_state then return end
  last_state = G.STATE
  for name, value in pairs(G.STATES) do
    if value == G.STATE then
      hub:log_breadcrumb("state: " .. name)
      return
    end
  end
end

for _, name in ipairs({ "sendWarnMessage", "sendErrorMessage" }) do
  local original = rawget(_G, name)
  if type(original) == "function" then
    _G[name] = function(message, logger, ...)
      if logger ~= "RainbowAnalytics" then
        pcall(hub.log_breadcrumb, hub, (logger and ("[" .. tostring(logger) .. "] ") or "") .. tostring(message), name == "sendErrorMessage" and "error" or "warning")
      end
      return original(message, logger, ...)
    end
  end
end

-- ─── Telling the player ────────────────────────────────────

local function wrap_text(text, width)
  local lines, line = {}, ""
  for word in tostring(text):gmatch("%S+") do
    if #line + #word + 1 > width and line ~= "" then
      lines[#lines + 1] = line
      line = word
    else
      line = line == "" and word or (line .. " " .. word)
    end
  end
  if line ~= "" then lines[#lines + 1] = line end
  return lines
end

local function text_rows(text, scale, colour)
  local rows = {}
  for _, line in ipairs(wrap_text(text, 64)) do
    rows[#rows + 1] = { n = G.UIT.R, config = { align = "cm", padding = 0.02 }, nodes = {
      { n = G.UIT.T, config = { text = line, scale = scale or 0.35, colour = colour or G.C.UI.TEXT_LIGHT, shadow = true } },
    } }
  end
  return rows
end

local function prompt_definition()
  local d = hub:describe()
  local nodes = {}
  local function add(rows) for _, r in ipairs(rows) do nodes[#nodes + 1] = r end end
  local ask = hub:needs_answer()
  add(text_rows("Rainbow Analytics", 0.6, G.C.WHITE))
  add(text_rows((ask and "These mods would like to send crash reports to their authors: " or "These mods send crash reports to their authors: ") .. table.concat(d.mods, ", "), 0.4))
  add(text_rows(d.sent, 0.32))
  add(text_rows(d.never, 0.32))
  local held = hub:held_reports()
  if ask and #held > 0 then
    add(text_rows(string.format("%d crash report%s from earlier %s waiting on this computer.", #held, #held == 1 and "" or "s", #held == 1 and "is" or "are"), 0.35, G.C.GOLD))
  end
  local buttons = {}
  if ask then
    buttons[#buttons + 1] = UIBox_button({ button = "rainbow_consent_all", label = { "Send crash reports and usage" }, minw = 5, colour = G.C.GREEN })
    buttons[#buttons + 1] = UIBox_button({ button = "rainbow_consent_crashes", label = { "Crash reports only" }, minw = 4, colour = G.C.BLUE })
    buttons[#buttons + 1] = UIBox_button({ button = "rainbow_consent_none", label = { "Send nothing" }, minw = 3, colour = G.C.RED })
  else
    add(text_rows("You can switch this off any time in Mods > Rainbow Analytics > Config.", 0.32, G.C.GOLD))
    buttons[#buttons + 1] = UIBox_button({ button = "rainbow_notice_ok", label = { "OK" }, minw = 3, colour = G.C.GREEN })
    buttons[#buttons + 1] = UIBox_button({ button = "rainbow_consent_none", label = { "Turn it off" }, minw = 3, colour = G.C.RED })
  end
  nodes[#nodes + 1] = { n = G.UIT.R, config = { align = "cm", padding = 0.1 }, nodes = buttons }
  return create_UIBox_generic_options({ no_back = true, contents = nodes })
end

local function close_prompt()
  if G.FUNCS.exit_overlay_menu then G.FUNCS.exit_overlay_menu() end
end

local function define_buttons()
  G.FUNCS.rainbow_consent_all = function() hub:set_consent(true, true) close_prompt() end
  G.FUNCS.rainbow_consent_crashes = function() hub:set_consent(true, false) close_prompt() end
  G.FUNCS.rainbow_consent_none = function() hub:set_consent(false, false) hub:mark_notice_shown() close_prompt() end
  G.FUNCS.rainbow_notice_ok = function() hub:mark_notice_shown() close_prompt() end
end

local prompted = false
local function maybe_prompt()
  if prompted or not (hub:needs_answer() or hub:needs_notice()) then return end
  if not (G and G.STATES and G.STATE == G.STATES.MENU and G.MAIN_MENU_UI) or G.OVERLAY_MENU then return end
  prompted = true
  define_buttons()
  G.FUNCS.overlay_menu({ definition = prompt_definition() })
end

-- ─── Config tab ────────────────────────────────────────────

local ui = {}
local function refresh_ui()
  local c = hub:consent()
  ui.crashes, ui.usage, ui.dev = c.crashes, c.usage, dev_machine
end

this_mod.config_tab = function()
  refresh_ui()
  local d = hub:describe()
  local nodes = {}
  for _, r in ipairs(text_rows(#d.mods > 0 and ("Mods using Rainbow: " .. table.concat(d.mods, ", ")) or "No installed mod uses Rainbow yet, so nothing is sent.", 0.35)) do nodes[#nodes + 1] = r end
  nodes[#nodes + 1] = create_toggle({ label = "Send crash reports to mod authors", ref_table = ui, ref_value = "crashes", callback = function(on) hub:set_consent(on, on and ui.usage or false) refresh_ui() end })
  nodes[#nodes + 1] = create_toggle({ label = "Send usage events too", ref_table = ui, ref_value = "usage", callback = function(on) if on and not hub:consent().crashes then hub:set_consent(true, true) else hub:set_consent(nil, on) end refresh_ui() end })
  nodes[#nodes + 1] = create_toggle({ label = "I make mods (send to Development data)", ref_table = ui, ref_value = "dev", callback = function(on) set_dev_machine(on) end })
  for _, r in ipairs(text_rows(d.never, 0.3)) do nodes[#nodes + 1] = r end
  return { n = G.UIT.ROOT, config = { r = 0.1, minw = 8, align = "tm", padding = 0.2, colour = G.C.BLACK }, nodes = nodes }
end

-- ─── Start ─────────────────────────────────────────────────

hub:start()

local wrapped_quit
local function wrap_quit()
  if love.quit == wrapped_quit and wrapped_quit then return end
  local previous = love.quit
  wrapped_quit = function(...)
    pcall(hub.shutdown, hub)
    if previous then return previous(...) end
  end
  love.quit = wrapped_quit
end

local game_update = Game.update
function Game:update(dt)
  local ok, err = pcall(function()
    wrap_errorhandler()
    wrap_quit()
    note_state()
    maybe_prompt()
    hub:tick(dt)
  end)
  if not ok and not Rainbow._warned then
    Rainbow._warned = true
    log("warning", "[Rainbow] " .. tostring(err))
  end
  return game_update(self, dt)
end

wrap_errorhandler()
wrap_quit()
