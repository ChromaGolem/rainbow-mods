-- A fake of the parts of the loader API the steamodded adapter uses, shared by the unit tests and
-- the end-to-end test. Pass options.http = function(url, body) return code, text end to send
-- requests for real (the end-to-end test does).
local t = require("lib")
local Core = require("rainbow_core")

local MOD_DIR = t.root .. "/steamodded/RainbowAnalytics/"

local function read(path)
  local f = assert(io.open(path, "rb"))
  local s = f:read("*a")
  f:close()
  return s
end

-- Builds a fresh fake Balatro and loads Rainbow into it, as Steamodded's loader does
local function boot(options)
  options = options or {}
  local env = { requests = {}, files = options.files or {}, overlays = {}, logs = {} }
  local fs = {
    read = function(path) return env.files[path] end,
    write = function(path, text) env.files[path] = text return true end,
    createDirectory = function() return true end,
    getInfo = function(path) return env.files[path] and { type = "file" } or nil end,
    remove = function(path) env.files[path] = nil return true end,
  }
  _G.love = {
    filesystem = fs,
    system = { getOS = function() return "Windows" end },
    getVersion = function() return 11, 5, 0, "Mysterious Mysteries" end,
    errorhandler = function(msg) env.crash_screen = tostring(msg) return function() end end,
  }
  _G.VERSION = "1.0.1o-FULL"
  _G.MODDED_VERSION = "1.0.0~BETA-1503a"
  _G.sendWarnMessage = function(msg, logger) env.logs[#env.logs + 1] = "WARN " .. tostring(logger) .. " " .. tostring(msg) end
  _G.sendErrorMessage = function(msg, logger) env.logs[#env.logs + 1] = "ERROR " .. tostring(logger) .. " " .. tostring(msg) end
  _G.sendInfoMessage = function(msg, logger) env.logs[#env.logs + 1] = "INFO " .. tostring(logger) .. " " .. tostring(msg) end
  _G.Rainbow = nil
  local rainbow_meta = { id = "RainbowAnalytics", name = "Rainbow Analytics", version = "0.1.0", path = MOD_DIR, can_load = true, config = { mode = options.mode or "notice", server = options.server } }
  _G.SMODS = {
    Mods = {
      Steamodded = { id = "Steamodded", version = "1.0.0~BETA-1503a", can_load = true },
      Lovely = { id = "Lovely", version = "0.8.0", can_load = true },
      RainbowAnalytics = rainbow_meta,
      BetterJokers = { id = "BetterJokers", name = "Better Jokers", version = "2.1.0", can_load = true },
      Broken = { id = "Broken", version = "1.0", can_load = false },
    },
    load_file = function(path)
      return assert(load(read(MOD_DIR .. path), '=[SMODS RainbowAnalytics "' .. path .. '"]'))
    end,
    current_mod = rainbow_meta,
  }
  package.loaded["SMODS.https"] = nil
  package.preload["SMODS.https"] = function()
    if options.no_https then error("module 'SMODS.https' not found") end
    return { asyncRequest = function(url, opts, cb)
      if options.http then
        local code, text = options.http(url, opts.data)
        env.real = (env.real or 0) + 1
        return cb(code, text, {})
      end
      env.requests[#env.requests + 1] = { url = url, opts = opts, cb = cb }
    end }
  end
  _G.G = {
    STATES = { MENU = 11, SHOP = 5, SELECTING_HAND = 1 },
    STATE = 1,
    C = { UI = { TEXT_LIGHT = {} }, WHITE = {}, GOLD = {}, GREEN = {}, BLUE = {}, RED = {}, BLACK = {} },
    UIT = { R = 1, C = 2, T = 3, ROOT = 0 },
    FUNCS = {
      overlay_menu = function(args) env.overlays[#env.overlays + 1] = args.definition G.OVERLAY_MENU = true end,
      exit_overlay_menu = function() G.OVERLAY_MENU = nil end,
    },
    GAME = { round_resets = { ante = 3 }, round = 7, stake = 2, selected_back = { name = "Red Deck" } },
  }
  _G.UIBox_button = function(args) return { button = args.button, label = args.label } end
  _G.create_UIBox_generic_options = function(args) return { generic = true, contents = args.contents } end
  _G.create_toggle = function(args) return { toggle = true, label = args.label, ref_table = args.ref_table, ref_value = args.ref_value, callback = args.callback } end
  _G.Game = { update = function(self, dt) env.game_updates = (env.game_updates or 0) + 1 end }

  assert(load(read(MOD_DIR .. "main.lua"), '=[SMODS RainbowAnalytics "main.lua"]'))()
  SMODS.current_mod = nil
  env.rainbow_meta = rainbow_meta
  return env
end

local function load_mod(id, register_opts)
  SMODS.current_mod = SMODS.Mods[id]
  local rb = Rainbow.register(register_opts or { key = t.KEY_A })
  SMODS.current_mod = nil
  return rb
end

local function sent(env)
  local out = {}
  for _, r in ipairs(env.requests) do
    for _, e in ipairs(Core.json.decode(r.opts.data)) do e._url = r.url out[#out + 1] = e end
  end
  return out
end

local function answer(env, code)
  local open = env.requests
  env.requests = {}
  for _, r in ipairs(open) do r.cb(code or 200, "{}", {}) end
end

return { boot = boot, load_mod = load_mod, sent = sent, answer = answer }
