-- A fake of the parts of the loader API the cet adapter uses, shared by the unit tests and
-- the end-to-end test. Pass options.http = function(url, body) return code, text end to send
-- requests for real (the end-to-end test does).
local t = require("lib")
local Core = require("rainbow_core")

local MOD_DIR = t.root .. "/cet/RainbowAnalytics/"

local function read(path)
  local f = assert(io.open(path, "rb"))
  local s = f:read("*a")
  f:close()
  return s
end

local function boot(options)
  options = options or {}
  local env = { files = options.files or {}, events = {}, requests = {}, printed = {}, buttons = {}, checkboxes = {} }
  local G = setmetatable({}, { __index = _G })
  G._G = G
  G.print = function(...) env.printed[#env.printed + 1] = table.concat({ ... }, " ") end
  G.require = function(name)
    local chunk = assert(load(read(MOD_DIR .. name .. ".lua"), "@" .. name .. ".lua"))
    setfenv(chunk, G)
    return chunk()
  end
  -- CET's io only reaches the mod's own folder
  G.io = {
    open = function(name, mode)
      if mode == "w" then
        local buffer = {}
        return { write = function(_, s) buffer[#buffer + 1] = s end, close = function() env.files[name] = table.concat(buffer) end }
      end
      if env.files[name] == nil then return nil end
      return { read = function() return env.files[name] end, close = function() end }
    end,
  }
  G.registerForEvent = function(name, fn) env.events[name] = fn end
  G.GetVersion = function() return "v1.35.1" end
  G.Game = {
    GetSystemRequestsHandler = function() return { GetGameVersion = function() return "2.51" end } end,
    GetPlayer = function() return options.in_game and {} or nil end,
  }
  G.GetMod = function(name) return options.mods and options.mods[name] or nil end
  if not options.no_http then
    G.Codeware = { Version = function() return "1.19.0" end }
    G.NewProxy = function(spec)
      env.proxy = spec
      return { Target = function() return "target" end, Function = function(_, name) return name end }
    end
    G.HttpCallback = { Create = function(target, fn) return { target = target, fn = fn } end }
    G.HttpHeader = { Create = function(name, value) return { name = name, value = value } end }
    G.AsyncHttpClient = {
      Post = function(callback, url, body, headers)
        if options.http then
          local code, text = options.http(url, body)
          env.real = (env.real or 0) + 1
          return env.proxy.OnRainbowResponse.callback({
            GetStatusCode = function() return code end,
            GetText = function() return text end,
            HasHeader = function() return false end,
          })
        end
        env.requests[#env.requests + 1] = { callback = callback, url = url, body = body, headers = headers }
      end,
    }
  end
  G.ImGuiCond = { FirstUseEver = 4 }
  G.ImGui = {
    SetNextWindowSize = function() end,
    Begin = function(title, open) return open, true end,
    End = function() end,
    TextWrapped = function(s) env.window_text = (env.window_text or "") .. s .. "\n" end,
    Separator = function() end,
    SameLine = function() end,
    Button = function(label) env.buttons[#env.buttons + 1] = label return env.press == label end,
    Checkbox = function(label, value) env.checkboxes[label] = value if env.toggle == label then return not value, true end return value, false end,
  }
  local chunk = assert(load(read(MOD_DIR .. "init.lua"), "@init.lua"))
  setfenv(chunk, G)
  env.Rainbow = chunk()
  env.G = G
  env.respond = function(code, text)
    local open = env.requests
    env.requests = {}
    for _, r in ipairs(open) do
      env.proxy.OnRainbowResponse.callback({
        GetStatusCode = function() return code or 200 end,
        GetText = function() return text or "{}" end,
        HasHeader = function() return false end,
      })
    end
  end
  env.sent = function()
    local out = {}
    for _, r in ipairs(env.requests) do
      for _, e in ipairs(Core.json.decode(r.body)) do e._url = r.url out[#out + 1] = e end
    end
    return out
  end
  return env
end

return { boot = boot }
