--[[
rainbow_core.lua: the shared core of Rainbow Analytics' Lua mod libraries.

This file is the same in every Lua loader package (Steamodded for Balatro, Garry's Mod, Cyber
Engine Tweaks for Cyberpunk 2077, Script Extender for Baldur's Gate 3, UE4SS for Hogwarts Legacy).
It runs on LuaJIT, Lua 5.1 and Lua 5.4. Each package wraps it with a small adapter that knows the
loader: how to make HTTP requests, where to keep files, how errors reach Lua, and how to ask the
player. Mod authors never load this file themselves; they depend on the Rainbow library mod and
call Rainbow.register{ id = "my_mod", key = "rbm_..." }.

What it does, for every mod that registered on this install:
  - one random install id, shared by all of them (never a Steam id, user name or save data)
  - one consent state: "notice" (crash reports on, the player is told once and can switch them
    off) or "ask" (nothing is sent until the player says yes)
  - one offline queue on disk, batches every few seconds, retries with backoff, honours the
    server's rate limits
  - error attribution: an error goes to a mod only when that mod's code is in the stack
  - the list of loaded mods, sent once per change, and its modpack hash on every event
  - user names, Steam ids and home folders scrubbed out of messages and stack traces

Source: lua in https://github.com/ChromaGolem/rainbow-mods
Version: 0.2.0

MIT License, Copyright (c) 2026 Chroma Golem Inc. Full text at the end of this file.
]]

local Core = {
  _VERSION = "0.2.0",
  _DESCRIPTION = "Shared core of the Rainbow Analytics Lua mod libraries",
  _LICENSE = "MIT",
}

local DEFAULT_HOST = "https://rainbowanalytics.gg"
local MOD_KEY_PATTERN = "^rbm_%x+$"

local floor, abs, huge = math.floor, math.abs, math.huge
local concat, insert, remove = table.concat, table.insert, table.remove
local byte, char, format, sub = string.byte, string.char, string.format, string.sub

-- Script Extender (Baldur's Gate 3) maps require to its own file loader, which logs an error
-- for a missing file, so only ask for "bit" elsewhere
local has_bit, bit = false, nil
if type(rawget(_G, "Ext")) ~= "table" then has_bit, bit = pcall(require, "bit") end
if not has_bit or type(bit) ~= "table" then bit = rawget(_G, "bit") end
if type(bit) ~= "table" or not bit.ror then bit = nil end
-- Lua 5.3+ (Script Extender, UE4SS) has no bit library but has integer operators. They're
-- loaded from a string so Lua 5.1 never has to parse them.
if not bit and type(_VERSION) == "string" and _VERSION >= "Lua 5.3" and type(load) == "function" then
  local ok, made = pcall(function()
    return load([[
      local floor = math.floor
      local function tobit(x)
        x = floor(x) & 0xffffffff
        if x >= 0x80000000 then x = x - 0x100000000 end
        return x
      end
      local function fold(op, ...)
        local r = select(1, ...)
        for i = 2, select("#", ...) do r = op(r, (select(i, ...))) end
        return tobit(r)
      end
      return {
        tobit = tobit,
        band = function(...) return fold(function(a, b) return floor(a) & floor(b) end, ...) end,
        bor = function(...) return fold(function(a, b) return floor(a) | floor(b) end, ...) end,
        bxor = function(...) return fold(function(a, b) return floor(a) ~ floor(b) end, ...) end,
        bnot = function(a) return tobit(~floor(a)) end,
        rshift = function(a, n) return tobit((floor(a) & 0xffffffff) >> n) end,
        ror = function(a, n)
          a = floor(a) & 0xffffffff
          return tobit(((a >> n) | (a << (32 - n))) & 0xffffffff)
        end,
      }
    ]])()
  end)
  if ok and type(made) == "table" then bit = made end
end
local unpack = table.unpack or unpack

-- ─── Small helpers ─────────────────────────────────────────

local function is_number(v)
  return type(v) == "number" and v == v and v ~= huge and v ~= -huge
end

local function round(x) return floor(x + 0.5) end

-- At most n bytes, never cutting a UTF-8 character in half
local function truncate(s, n)
  s = tostring(s)
  if #s <= n then return s end
  local cut = n
  while cut > 0 do
    local b = byte(s, cut + 1)
    if not b or b < 0x80 or b >= 0xC0 then break end
    cut = cut - 1
  end
  return sub(s, 1, cut)
end

local function trim(s) return (tostring(s):gsub("^%s+", ""):gsub("%s+$", "")) end

local function copy(t)
  local out = {}
  for k, v in pairs(t or {}) do out[k] = v end
  return out
end

local function count_keys(t)
  local n = 0
  for _ in pairs(t) do n = n + 1 end
  return n
end

-- A table counts as a list when its keys are exactly 1..n (n > 0)
local function is_list(t)
  local n = #t
  if n == 0 then return false end
  return count_keys(t) == n
end

-- Plain substring search (no Lua patterns)
local function find_plain(haystack, needle)
  if needle == nil or needle == "" then return nil end
  return string.find(haystack, needle, 1, true)
end

-- ─── JSON ──────────────────────────────────────────────────

local json = {}

local escapes = { ['"'] = '\\"', ["\\"] = "\\\\", ["\b"] = "\\b", ["\f"] = "\\f", ["\n"] = "\\n", ["\r"] = "\\r", ["\t"] = "\\t" }

-- Replaces bytes that aren't valid UTF-8 with "?", so one odd file name can't make a batch unreadable
local function valid_utf8(s)
  if not s:find("[\128-\255]") then return s end
  local out, i, n = {}, 1, #s
  while i <= n do
    local c = byte(s, i)
    local len = c < 0x80 and 1 or (c >= 0xC2 and c < 0xE0) and 2 or (c >= 0xE0 and c < 0xF0) and 3 or (c >= 0xF0 and c < 0xF5) and 4 or 0
    local ok = len > 0 and i + len - 1 <= n
    for j = i + 1, i + len - 1 do
      if not ok then break end
      local cc = byte(s, j)
      ok = cc >= 0x80 and cc < 0xC0
    end
    if ok then
      out[#out + 1] = sub(s, i, i + len - 1)
      i = i + len
    else
      out[#out + 1] = "?"
      i = i + 1
    end
  end
  return concat(out)
end

local function encode_string(s)
  s = valid_utf8(s)
  return '"' .. s:gsub('[%c"\\]', function(c)
    return escapes[c] or format("\\u%04x", byte(c))
  end) .. '"'
end

local function encode_number(n)
  if not is_number(n) then return "null" end
  if n == floor(n) and abs(n) < 2 ^ 53 then return format("%d", n) end
  return format("%.14g", n)
end

local encode_value

local function encode_table(t, depth)
  if depth > 20 then error("json: nested too deep") end
  local out = {}
  if is_list(t) then
    for i = 1, #t do out[i] = encode_value(t[i], depth + 1) end
    return "[" .. concat(out, ",") .. "]"
  end
  local keys = {}
  for k in pairs(t) do
    if type(k) == "string" then keys[#keys + 1] = k end
  end
  table.sort(keys)
  for i, k in ipairs(keys) do out[i] = encode_string(k) .. ":" .. encode_value(t[k], depth + 1) end
  return "{" .. concat(out, ",") .. "}"
end

encode_value = function(v, depth)
  local kind = type(v)
  if kind == "string" then return encode_string(v)
  elseif kind == "number" then return encode_number(v)
  elseif kind == "boolean" then return v and "true" or "false"
  elseif kind == "table" then return encode_table(v, depth or 0)
  end
  return "null"
end

json.encode = function(v) return encode_value(v, 0) end
json.null = setmetatable({}, { __tostring = function() return "null" end })

local function decode_error(text, i, what)
  error(format("json: %s at character %d", what, i), 0)
end

local decode_value

local function skip(text, i)
  return text:find("[^ \t\r\n]", i) or #text + 1
end

local function decode_string(text, i)
  local out, j = {}, i + 1
  while true do
    local c = sub(text, j, j)
    if c == "" then decode_error(text, j, "unfinished string") end
    if c == '"' then return concat(out), j + 1 end
    if c == "\\" then
      local e = sub(text, j + 1, j + 1)
      local simple = ({ b = "\b", f = "\f", n = "\n", r = "\r", t = "\t", ['"'] = '"', ["\\"] = "\\", ["/"] = "/" })[e]
      if simple then
        out[#out + 1] = simple
        j = j + 2
      elseif e == "u" then
        local code = tonumber(sub(text, j + 2, j + 5), 16)
        if not code then decode_error(text, j, "bad \\u escape") end
        j = j + 6
        if code >= 0xD800 and code < 0xDC00 and sub(text, j, j + 1) == "\\u" then
          local low = tonumber(sub(text, j + 2, j + 5), 16)
          if low and low >= 0xDC00 and low < 0xE000 then
            code = 0x10000 + (code - 0xD800) * 0x400 + (low - 0xDC00)
            j = j + 6
          end
        end
        if code < 0x80 then out[#out + 1] = char(code)
        elseif code < 0x800 then out[#out + 1] = char(0xC0 + floor(code / 64), 0x80 + code % 64)
        elseif code < 0x10000 then out[#out + 1] = char(0xE0 + floor(code / 4096), 0x80 + floor(code / 64) % 64, 0x80 + code % 64)
        else out[#out + 1] = char(0xF0 + floor(code / 262144), 0x80 + floor(code / 4096) % 64, 0x80 + floor(code / 64) % 64, 0x80 + code % 64)
        end
      else
        decode_error(text, j, "bad escape")
      end
    else
      local stop = text:find('["\\]', j) or #text + 1
      out[#out + 1] = sub(text, j, stop - 1)
      j = stop
    end
  end
end

decode_value = function(text, i, depth)
  if depth > 50 then decode_error(text, i, "nested too deep") end
  i = skip(text, i)
  local c = sub(text, i, i)
  if c == "{" then
    local t = {}
    i = skip(text, i + 1)
    if sub(text, i, i) == "}" then return t, i + 1 end
    while true do
      if sub(text, i, i) ~= '"' then decode_error(text, i, "expected a key") end
      local key
      key, i = decode_string(text, i)
      i = skip(text, i)
      if sub(text, i, i) ~= ":" then decode_error(text, i, "expected ':'") end
      local value
      value, i = decode_value(text, i + 1, depth + 1)
      t[key] = value
      i = skip(text, i)
      local d = sub(text, i, i)
      if d == "}" then return t, i + 1 end
      if d ~= "," then decode_error(text, i, "expected ',' or '}'") end
      i = skip(text, i + 1)
    end
  elseif c == "[" then
    local t = {}
    i = skip(text, i + 1)
    if sub(text, i, i) == "]" then return t, i + 1 end
    while true do
      local value
      value, i = decode_value(text, i, depth + 1)
      t[#t + 1] = value
      i = skip(text, i)
      local d = sub(text, i, i)
      if d == "]" then return t, i + 1 end
      if d ~= "," then decode_error(text, i, "expected ',' or ']'") end
      i = i + 1
    end
  elseif c == '"' then
    return decode_string(text, i)
  elseif text:find("^true", i) then return true, i + 4
  elseif text:find("^false", i) then return false, i + 5
  elseif text:find("^null", i) then return json.null, i + 4
  end
  local number = text:match("^-?%d+%.?%d*[eE]?[-+]?%d*", i)
  if not number or number == "" or not tonumber(number) then decode_error(text, i, "unexpected '" .. c .. "'") end
  return tonumber(number), i + #number
end

json.decode = function(text)
  local value, i = decode_value(text, 1, 0)
  if skip(text, i) <= #text then decode_error(text, i, "trailing characters") end
  return value
end

-- Parsed JSON, or nil for anything empty or malformed
local function parse_json(text)
  if type(text) ~= "string" or not text:find("%S") then return nil end
  local ok, value = pcall(json.decode, text)
  if ok then return value end
  return nil
end


Core.json = json

-- ─── SHA-256 (for the modpack hash) ────────────────────────
-- Pure Lua on LuaJIT's bit library. A loader without it can hand in its own hex SHA-256
-- (Garry's Mod has util.SHA256); without either, events go without a modpack hash and the
-- server works it out from the mod list.

local pure_sha256
do
  if bit then
    local K = {
      0x428a2f98, 0x71374491, 0xb5c0fbcf, 0xe9b5dba5, 0x3956c25b, 0x59f111f1, 0x923f82a4, 0xab1c5ed5,
      0xd807aa98, 0x12835b01, 0x243185be, 0x550c7dc3, 0x72be5d74, 0x80deb1fe, 0x9bdc06a7, 0xc19bf174,
      0xe49b69c1, 0xefbe4786, 0x0fc19dc6, 0x240ca1cc, 0x2de92c6f, 0x4a7484aa, 0x5cb0a9dc, 0x76f988da,
      0x983e5152, 0xa831c66d, 0xb00327c8, 0xbf597fc7, 0xc6e00bf3, 0xd5a79147, 0x06ca6351, 0x14292967,
      0x27b70a85, 0x2e1b2138, 0x4d2c6dfc, 0x53380d13, 0x650a7354, 0x766a0abb, 0x81c2c92e, 0x92722c85,
      0xa2bfe8a1, 0xa81a664b, 0xc24b8b70, 0xc76c51a3, 0xd192e819, 0xd6990624, 0xf40e3585, 0x106aa070,
      0x19a4c116, 0x1e376c08, 0x2748774c, 0x34b0bcb5, 0x391c0cb3, 0x4ed8aa4a, 0x5b9cca4f, 0x682e6ff3,
      0x748f82ee, 0x78a5636f, 0x84c87814, 0x8cc70208, 0x90befffa, 0xa4506ceb, 0xbef9a3f7, 0xc67178f2,
    }

    local function sha(msg)
      local band, bor, bxor, bnot, rshift, ror, tobit = bit.band, bit.bor, bit.bxor, bit.bnot, bit.rshift, bit.ror, bit.tobit
      local length = #msg
      local bits = length * 8
      msg = msg .. "\128" .. string.rep("\0", (55 - length) % 64)
      -- 64-bit big-endian length (the high word only matters past 512 MB)
      local high = floor(bits / 2 ^ 32)
      local low = bits % 2 ^ 32
      msg = msg .. char(floor(high / 2 ^ 24) % 256, floor(high / 2 ^ 16) % 256, floor(high / 2 ^ 8) % 256, high % 256,
        floor(low / 2 ^ 24) % 256, floor(low / 2 ^ 16) % 256, floor(low / 2 ^ 8) % 256, low % 256)

      local h0, h1, h2, h3 = tobit(0x6a09e667), tobit(0xbb67ae85), tobit(0x3c6ef372), tobit(0xa54ff53a)
      local h4, h5, h6, h7 = tobit(0x510e527f), tobit(0x9b05688c), tobit(0x1f83d9ab), tobit(0x5be0cd19)
      local w = {}
      for chunk = 1, #msg, 64 do
        for i = 0, 15 do
          local a, b, c, d = byte(msg, chunk + i * 4, chunk + i * 4 + 3)
          w[i] = tobit(a * 2 ^ 24 + b * 2 ^ 16 + c * 2 ^ 8 + d)
        end
        for i = 16, 63 do
          local x, y = w[i - 15], w[i - 2]
          local s0 = bxor(ror(x, 7), ror(x, 18), rshift(x, 3))
          local s1 = bxor(ror(y, 17), ror(y, 19), rshift(y, 10))
          w[i] = tobit(w[i - 16] + s0 + w[i - 7] + s1)
        end
        local a, b, c, d, e, f, g, h = h0, h1, h2, h3, h4, h5, h6, h7
        for i = 0, 63 do
          local S1 = bxor(ror(e, 6), ror(e, 11), ror(e, 25))
          local ch = bxor(band(e, f), band(bnot(e), g))
          local t1 = tobit(h + S1 + ch + K[i + 1] + w[i])
          local S0 = bxor(ror(a, 2), ror(a, 13), ror(a, 22))
          local maj = bxor(band(a, b), band(a, c), band(b, c))
          local t2 = tobit(S0 + maj)
          h, g, f, e, d, c, b, a = g, f, e, tobit(d + t1), c, b, a, tobit(t1 + t2)
        end
        h0, h1, h2, h3 = tobit(h0 + a), tobit(h1 + b), tobit(h2 + c), tobit(h3 + d)
        h4, h5, h6, h7 = tobit(h4 + e), tobit(h5 + f), tobit(h6 + g), tobit(h7 + h)
      end
      local out = {}
      for i, v in ipairs({ h0, h1, h2, h3, h4, h5, h6, h7 }) do
        if v < 0 then v = v + 2 ^ 32 end
        out[i] = char(floor(v / 2 ^ 24) % 256, floor(v / 2 ^ 16) % 256, floor(v / 2 ^ 8) % 256, v % 256)
      end
      return concat(out)
    end
    pure_sha256 = sha
  end
end

local function to_hex(raw)
  return (raw:gsub(".", function(c) return format("%02x", byte(c)) end))
end

-- Hex SHA-256 of s, or nil when this Lua can't hash
function Core.sha256_hex(s, fallback)
  if pure_sha256 then return to_hex(pure_sha256(s)) end
  if fallback then
    local ok, hex = pcall(fallback, s)
    if ok and type(hex) == "string" and #hex == 64 then return hex:lower() end
  end
  return nil
end

-- ─── Privacy: scrubbing ────────────────────────────────────
-- Stack traces and messages carry file paths, and file paths carry user names. These go before
-- anything is queued: home folders, Steam ids in both forms, and e-mail addresses.

function Core.scrub(text)
  text = tostring(text or "")
  text = text:gsub("([A-Za-z]:[\\/]+[Uu][Ss][Ee][Rr][Ss][\\/]+)[^\\/\r\n\"':]+", "%1<user>")
  text = text:gsub("([A-Za-z]:[\\/]+[Dd]ocuments and [Ss]ettings[\\/]+)[^\\/\r\n\"':]+", "%1<user>")
  text = text:gsub("(/[Uu]sers/)[^/\r\n\"':]+", "%1<user>")
  text = text:gsub("(/home/)[^/\r\n\"':]+", "%1<user>")
  text = text:gsub("(/var/home/)[^/\r\n\"':]+", "%1<user>")
  text = text:gsub("7656119%d%d%d%d%d%d%d%d%d%d", "<steamid>")
  text = text:gsub("STEAM_%d:%d:%d+", "<steamid>")
  text = text:gsub("%[U:%d:%d+%]", "<steamid>")
  text = text:gsub("[%w%._%%+%-]+@[%w%-]+%.[%w%.%-]+", "<email>")
  return text
end

-- ─── Mod list and modpack hash ─────────────────────────────

local MAX_MODS = 500

-- Cleans a loader's mod list: { {id=, version=}, ... }, deduplicated, at most 500
function Core.clean_mods(list)
  local out, seen = {}, {}
  for _, m in ipairs(list or {}) do
    if type(m) == "table" and m.id ~= nil and tostring(m.id) ~= "" then
      local id = truncate(trim(m.id), 128)
      local version = truncate(trim(m.version or "0"), 64)
      if version == "" then version = "0" end
      local line = id:lower() .. "@" .. version
      if not seen[line] then
        seen[line] = true
        out[#out + 1] = { id = id, version = version }
        if #out >= MAX_MODS then break end
      end
    end
  end
  return out
end

-- First 16 hex chars of SHA-256 over sorted, deduplicated "lowercase id@version" lines
function Core.modpack_hash(mods, sha_fallback)
  local lines, seen = {}, {}
  for _, m in ipairs(mods) do
    local line = tostring(m.id):lower() .. "@" .. tostring(m.version)
    if not seen[line] then
      seen[line] = true
      lines[#lines + 1] = line
    end
  end
  table.sort(lines)
  local hex = Core.sha256_hex(concat(lines, "\n"), sha_fallback)
  return hex and sub(hex, 1, 16) or nil
end

-- ─── The hub ───────────────────────────────────────────────
-- One per game install (per realm in Garry's Mod). Every registered mod shares it.

local Hub = {}
Hub.__index = Hub
local Mod = {}
Mod.__index = Mod

local FLUSH_INTERVAL = 10
local MAX_BATCH = 200
local MAX_QUEUED_PER_MOD = 1000
local MAX_MESSAGE = 8192
local MAX_FIELD_STRING = 256
local MAX_FIELDS = 40
local MAX_ERRORS_PER_MOD_PER_SESSION = 25
local MAX_HELD_REPORTS = 5
local HEARTBEAT_INTERVAL = 60
local MAX_BACKOFF = 600
local MAX_LOG_CRUMBS = 30
local MAX_NOTE_CRUMBS = 20
local PROGRESSION = { start = "Start", complete = "Complete", fail = "Fail" }
local SEVERITIES = { debug = true, info = true, warning = true, error = true, critical = true }

Core.Hub, Core.Mod = Hub, Mod

-- host: the adapter. Required: sdk_version, loader, host_game, store, post, now.
--   store.read(name) -> text|nil, store.write(name, text)
--   post(url, body, done(code, text, headers)) for one HTTP POST (async is fine)
--   now() -> seconds (os.time is fine); log(level, message) optional
--   device() -> { platform, os_version, manufacturer, device, engine_version } optional
--   mods() -> { {id=, version=}, ... } every loaded mod, optional
--   host_game_version(), loader_version() -> strings, optional
--   development(mod) -> bool, optional; sha256_hex(s) optional; random(a, b) optional
--   install_id(new_uuid) -> string, optional: an id the loader keeps itself
--   entropy() -> string, optional: clocks for ids where Lua has no os library
--   sessions = false, optional: this hub sends no session start/end (Script Extender's server
--     context, which runs beside a client context that already sends them)
--   mode: "notice" or "ask"
function Core.new_hub(host)
  local self = setmetatable({}, Hub)
  self.host = host
  self.mode = host.mode == "ask" and "ask" or "notice"
  self.server = host.server or DEFAULT_HOST
  self.mods, self.order = {}, {}
  self.state = {}
  self.queues = {}
  self.session_active = false
  self.session_id, self.session_num, self.session_start = "", 0, 0
  self.modpack_hash, self.mod_list = nil, {}
  self._since_flush, self._since_heartbeat = 0, 0
  self._log_crumbs = {}
  self._started = false
  return self
end

function Hub:log(level, message)
  if self.host.log then pcall(self.host.log, level, "[Rainbow] " .. tostring(message)) end
end

function Hub:now() return self.host.now() end

-- Random bytes for ids. Never math.random: games seed it for their own runs (Balatro's seeded
-- runs), and LuaJIT starts it at the same seed in every process, so every player would get the
-- same "random" install id. Entropy: the clock, CPU time, a fresh table's address and a counter,
-- hashed when SHA-256 is available.
local uuid_counter = 0
function Hub:_random_bytes()
  if self.host.random then
    local out = {}
    for i = 1, 16 do out[i] = self.host.random(0, 255) end
    return out
  end
  uuid_counter = uuid_counter + 1
  -- Script Extender has no os library: the adapter's entropy() stands in for the clocks
  local os_lib = rawget(_G, "os")
  local clocks = ""
  if self.host.entropy then
    local ok, e = pcall(self.host.entropy)
    if ok then clocks = tostring(e) end
  end
  if type(os_lib) == "table" then clocks = clocks .. "|" .. tostring(os_lib.time()) .. "|" .. tostring(os_lib.clock()) end
  local seed = table.concat({ clocks, tostring(self:now()), tostring({}), tostring(self), tostring(uuid_counter),
    tostring(collectgarbage and collectgarbage("count") or 0) }, "|")
  local hex = Core.sha256_hex(seed, self.host.sha256_hex)
  local out = {}
  if hex then
    for i = 1, 16 do out[i] = tonumber(sub(hex, i * 2 - 1, i * 2), 16) end
    return out
  end
  -- No hash: a Park-Miller generator seeded from the same string
  local state = 0
  for i = 1, #seed do state = (state * 31 + byte(seed, i)) % 2147483646 end
  state = state + 1
  for i = 1, 16 do
    state = (state * 16807) % 2147483647
    out[i] = state % 256
  end
  return out
end

function Hub:new_uuid()
  local bytes = self:_random_bytes()
  local hex = {}
  for i = 1, 16 do
    local b = bytes[i]
    if i == 7 then b = 0x40 + b % 16 end
    if i == 9 then b = 0x80 + b % 64 end
    hex[i] = format("%02x", b)
  end
  local h = concat(hex)
  return sub(h, 1, 8) .. "-" .. sub(h, 9, 12) .. "-" .. sub(h, 13, 16) .. "-" .. sub(h, 17, 20) .. "-" .. sub(h, 21, 32)
end

-- Saved state

function Hub:_read(name)
  local ok, text = pcall(self.host.store.read, name)
  if ok then return text end
  return nil
end

function Hub:_write(name, text)
  local ok, err = pcall(self.host.store.write, name, text)
  if not ok then self:log("warning", "couldn't save " .. name .. ": " .. tostring(err)) end
end

function Hub:save_state()
  self:_write("state.json", json.encode(self.state))
end

-- Queue file: one "mod key <TAB> event JSON" per line (JSON never holds a raw tab)
function Hub:save_queue()
  local lines = {}
  for _, key in ipairs(self:_queue_keys()) do
    for _, text in ipairs(self.queues[key].events) do lines[#lines + 1] = key .. "\t" .. text end
  end
  self:_write("queue.txt", concat(lines, "\n"))
end

function Hub:_queue_keys()
  local keys = {}
  for key in pairs(self.queues) do keys[#keys + 1] = key end
  table.sort(keys)
  return keys
end

function Hub:_load_queue()
  local text = self:_read("queue.txt")
  if type(text) ~= "string" then return end
  for line in text:gmatch("[^\n]+") do
    local key, event = line:match("^(rbm_%x+)\t(.+)$")
    if key then self:_queue(key).events[#self:_queue(key).events + 1] = event end
  end
end

function Hub:_queue(key)
  local q = self.queues[key]
  if not q then
    q = { events = {}, in_flight = 0, failures = 0, next_try = 0, paused_until = 0, warned = false }
    self.queues[key] = q
  end
  return q
end

function Hub:queued_count(key)
  if key then return self.queues[key] and #self.queues[key].events or 0 end
  local n = 0
  for _, q in pairs(self.queues) do n = n + #q.events end
  return n
end

-- Lifecycle

function Hub:start()
  if self._started then return end
  self._started = true
  self.state = parse_json(self:_read("state.json")) or {}
  if type(self.state) ~= "table" then self.state = {} end
  if self.host.install_id then
    -- The loader keeps one id for the whole install (Garry's Mod: shared by client and server)
    local ok, id = pcall(self.host.install_id, function() return self:new_uuid() end)
    if ok and type(id) == "string" and id ~= "" then self.state.install_id = id end
  end
  if type(self.state.install_id) ~= "string" or self.state.install_id == "" then
    self.state.install_id = self:new_uuid()
  end
  if type(self.state.held) ~= "table" then self.state.held = {} end
  self:_load_queue()
  self:refresh_mods()
  self:_recover_unfinished_session()
  self.session_num = (tonumber(self.state.session_num) or 0) + 1
  self.state.session_num = self.session_num
  self.session_id = self:new_uuid()
  self.session_start = self:now()
  self.session_active = true
  self.state.open_session = { id = self.session_id, num = self.session_num, start = self.session_start, last = self.session_start, keys = {} }
  self:save_state()
  for _, id in ipairs(self.order) do self:_start_mod_session(self.mods[id]) end
end

-- A game that was killed (or crashed natively) never sent its session end; send it now with
-- the length up to the last heartbeat
function Hub:_recover_unfinished_session()
  local open = self.state.open_session
  self.state.open_session = nil
  if type(open) ~= "table" or type(open.keys) ~= "table" then return end
  if not self:_crashes_allowed() then return end
  local function str(fn)
    if not fn then return nil end
    local ok, v = pcall(fn)
    if ok and v ~= nil and tostring(v) ~= "" then return truncate(tostring(v), 64) end
    return nil
  end
  for key, mod in pairs(open.keys) do
    if type(key) == "string" and key:match(MOD_KEY_PATTERN) then
      -- Older state kept only the mod's version here
      local build = type(mod) == "table" and mod.build or mod
      local e = {
        v = 2, category = "session_end", event_uuid = self:new_uuid(), user_id = self.state.install_id,
        client_ts = floor(tonumber(open.last) or self:now()), session_id = tostring(open.id or ""),
        session_num = tonumber(open.num) or 0, sdk_version = self.host.sdk_version,
        build = type(build) == "string" and build or "0",
        length = math.max(0, floor((tonumber(open.last) or 0) - (tonumber(open.start) or 0))),
        loader = self.host.loader, host_game = self.host.host_game, modpack_hash = self.modpack_hash,
        host_game_version = str(self.host.host_game_version), loader_version = str(self.host.loader_version),
        mod_id = type(mod) == "table" and type(mod.id) == "string" and mod.id or nil,
        environment = type(mod) == "table" and mod.dev and "development" or nil,
      }
      self:_push(key, json.encode(e))
    end
  end
end

function Hub:refresh_mods()
  local list = {}
  if self.host.mods then
    local ok, result = pcall(self.host.mods)
    if ok and type(result) == "table" then list = result end
  end
  for _, id in ipairs(self.order) do
    local m = self.mods[id]
    list[#list + 1] = { id = m.id, version = m.version }
  end
  self.mod_list = Core.clean_mods(list)
  self.modpack_hash = Core.modpack_hash(self.mod_list, self.host.sha256_hex)
  -- What changed means "send the list again", hash or not
  local lines = {}
  for i, m in ipairs(self.mod_list) do lines[i] = m.id:lower() .. "@" .. m.version end
  table.sort(lines)
  self.mods_signature = concat(lines, "\n")
end

-- Ends the session for every mod and sends what it can. Call when the game quits.
function Hub:shutdown()
  if not self.session_active then return end
  self.session_active = false
  local length = math.max(0, floor(self:now() - self.session_start))
  for _, id in ipairs(self.order) do
    local m = self.mods[id]
    local e = m:_new_event("session_end", nil, true)
    if e then
      e.length = length
      m:_enqueue(e, true)
    end
  end
  self.state.open_session = nil
  self:save_state()
  self:save_queue()
  self:flush(true)
end

-- Call every frame (or on a timer) with the seconds since the last call
function Hub:tick(dt)
  dt = tonumber(dt) or 0
  self._since_flush = self._since_flush + dt
  self._since_heartbeat = self._since_heartbeat + dt
  if self._since_heartbeat >= HEARTBEAT_INTERVAL and self.session_active then
    self._since_heartbeat = 0
    if self.state.open_session then self.state.open_session.last = self:now() end
    self:save_state()
  end
  if self._since_flush >= FLUSH_INTERVAL then
    self._since_flush = 0
    if self._dirty then
      self._dirty = false
      self:save_queue()
    end
    self:flush()
  end
end

-- Consent

-- Crash reports: on in notice mode unless the player switched them off; in ask mode only
-- after a yes
function Hub:_crashes_allowed()
  if self.state.crashes == false then return false end
  if self.mode == "ask" then return self.state.crashes == true end
  return true
end

function Hub:_usage_allowed()
  if not self:_crashes_allowed() then return false end
  if self.state.usage == false then return false end
  if self.mode == "ask" then return self.state.usage == true end
  return true
end

function Hub:consent()
  return { mode = self.mode, crashes = self:_crashes_allowed(), usage = self:_usage_allowed(), answered = self.state.crashes ~= nil }
end

-- In ask mode, true until the player has answered
function Hub:needs_answer()
  return self.mode == "ask" and self.state.crashes == nil and #self.order > 0
end

-- In notice mode, true until the one-time notice has been shown
function Hub:needs_notice()
  return self.mode == "notice" and not self.state.notice_shown and #self.order > 0 and self:_crashes_allowed()
end

function Hub:mark_notice_shown()
  self.state.notice_shown = true
  self:save_state()
end

-- crashes, usage: true, false, or nil to leave as is. Switching crash reports off also
-- switches usage off and throws away anything not sent yet.
function Hub:set_consent(crashes, usage)
  local was_allowed = self:_crashes_allowed()
  if crashes ~= nil then self.state.crashes = crashes and true or false end
  if usage ~= nil then self.state.usage = usage and true or false end
  if crashes == true and usage == nil and self.mode == "ask" and self.state.usage == nil then self.state.usage = false end
  if not self:_crashes_allowed() then
    self.queues = {}
    self.state.held = {}
    self:save_queue()
  elseif not was_allowed then
    self:_release_held()
    if self.session_active then
      for _, id in ipairs(self.order) do self:_start_mod_session(self.mods[id], true) end
    end
  end
  self:save_state()
end

-- Crash reports kept on this machine while waiting for the player's answer
function Hub:held_reports()
  local out = {}
  for _, r in ipairs(self.state.held) do out[#out + 1] = { mods = r.mods, summary = r.summary, at = r.at } end
  return out
end

function Hub:_hold(report)
  insert(self.state.held, report)
  while #self.state.held > MAX_HELD_REPORTS do remove(self.state.held, 1) end
  self:save_state()
end

function Hub:_release_held()
  for _, report in ipairs(self.state.held) do
    for _, item in ipairs(report.events or {}) do self:_push(item.key, item.event) end
  end
  self.state.held = {}
  self:save_queue()
end

-- What the notice or question tells the player, in plain words
function Hub:describe()
  local names = {}
  for _, id in ipairs(self.order) do names[#names + 1] = self.mods[id].name end
  return {
    mods = names,
    sent = "When one of these mods causes an error: the error message and stack trace, the game and "
      .. "loader versions, your list of installed mods, your operating system, and a random id made "
      .. "for this install. Mods that use it also send gameplay events they choose, like settings used.",
    never = "Never sent: your name, Steam id, IP-based location, save files, or anything outside these mods.",
  }
end

-- Registration

-- opts: id (required), key (required, rbm_...), name, version, sources (plain substrings that
-- appear in this mod's stack frames), usage (false: crash reports only), development
function Hub:register(opts)
  if type(opts) ~= "table" then error("Rainbow.register needs a table: { id = \"my_mod\", key = \"rbm_...\" }", 3) end
  local id = opts.id and trim(opts.id) or ""
  if id == "" then error("Rainbow.register: id is missing", 3) end
  local existing = self.mods[id]
  if existing then return existing end
  local key = trim(opts.key or "")
  local m = setmetatable({
    hub = self,
    id = truncate(id, 128),
    key = key,
    valid_key = key:match(MOD_KEY_PATTERN) ~= nil and #key == 36,
    name = truncate(trim(opts.name or id), 128),
    version = truncate(trim(opts.version or "0"), 64),
    sources = {},
    usage = opts.usage ~= false,
    development = opts.development,
    -- The mod's id on its store, where the loader knows it (Garry's Mod: Workshop id)
    workshop_id = (opts.workshop_id and tostring(opts.workshop_id) ~= "") and tostring(opts.workshop_id) or nil,
    fields = {},
    _notes = {},
    _errors = {}, _error_count = 0,
    _sent_mods = nil,
    _session_started = false,
  }, Mod)
  if m.version == "" then m.version = "0" end
  for _, s in ipairs(opts.sources or {}) do
    if type(s) == "string" and s ~= "" then m.sources[#m.sources + 1] = s end
  end
  if not m.valid_key then
    self:log("warning", format("%s: '%s' isn't a mod key. Copy the rbm_ key from the mod's Keys & setup page on rainbowanalytics.gg; nothing is sent until then.", m.id, key))
  end
  self.mods[m.id] = m
  self.order[#self.order + 1] = m.id
  if self._started then
    self:refresh_mods()
    self:_start_mod_session(m)
  end
  return m
end

function Hub:get(id) return self.mods[id] end

function Hub:_start_mod_session(m, force)
  if not m or (m._session_started and not force) or not self.session_active then return end
  if self.host.sessions == false then return end
  if self.state.open_session then
    local dev = m.development
    if dev == nil and self.host.development then
      local ok, v = pcall(self.host.development, m)
      dev = ok and v
    end
    self.state.open_session.keys[m.key] = { build = m.version, id = m.id, dev = dev and true or nil }
  end
  local e = m:_new_event("user", nil, true)
  if e then
    m._session_started = true
    m:_enqueue(e, true)
  end
end

-- Breadcrumbs: log lines shared by every mod, notes per mod

function Hub:log_breadcrumb(message, level)
  message = trim(tostring(message or ""))
  if message == "" then return end
  if #self._log_crumbs >= MAX_LOG_CRUMBS then remove(self._log_crumbs, 1) end
  insert(self._log_crumbs, { type = "log", level = level or "info", message = truncate(Core.scrub(message), 500), at = self:now() })
end

function Hub:_breadcrumbs(m)
  local all = {}
  for _, c in ipairs(self._log_crumbs) do all[#all + 1] = c end
  for _, c in ipairs(m._notes) do all[#all + 1] = c end
  if #all == 0 then return nil end
  table.sort(all, function(a, b) return a.at < b.at end)
  local t, out = self:now(), {}
  for i, c in ipairs(all) do
    out[i] = { type = c.type, level = c.level, message = c.message, category = c.category, ago_ms = math.max(0, round((t - c.at) * 1000)) }
  end
  return out
end

-- Errors and attribution

-- The registered mods whose code appears in this text, the one nearest the error first
function Hub:blame(text)
  text = tostring(text or "")
  local found = {}
  for _, id in ipairs(self.order) do
    local m = self.mods[id]
    local best
    for _, s in ipairs(m.sources) do
      local at = find_plain(text, s)
      if at and (not best or at < best) then best = at end
    end
    if best then found[#found + 1] = { mod = m, at = best } end
  end
  table.sort(found, function(a, b) return a.at < b.at end)
  local out = {}
  for i, f in ipairs(found) do out[i] = f.mod end
  return out
end

-- An error from the loader's error hook. Goes to every registered mod in the stack and nowhere
-- else. opts: fatal (the game is going down), realm, fields, mod (skip attribution)
-- Returns the number of mods it was queued (or held) for.
function Hub:report_error(message, traceback, opts)
  opts = opts or {}
  message = trim(tostring(message or "error"))
  traceback = tostring(traceback or "")
  local blamed = opts.mod and { opts.mod } or self:blame(message .. "\n" .. traceback)
  if #blamed == 0 then return 0 end
  local others = {}
  for _, m in ipairs(blamed) do others[#others + 1] = m.id end
  local text = message
  if traceback ~= "" and not find_plain(message, traceback) then text = message .. "\n" .. traceback end
  text = truncate(Core.scrub(text), MAX_MESSAGE)
  local held = { mods = {}, summary = truncate(Core.scrub(message), 200), at = self:now(), events = {} }
  local count = 0
  for _, m in ipairs(blamed) do
    local key = truncate(Core.scrub(message), 500)
    if not m._errors[key] and m._error_count < MAX_ERRORS_PER_MOD_PER_SESSION then
      m._errors[key] = true
      m._error_count = m._error_count + 1
      local fields = copy(opts.fields)
      if opts.fatal then fields.fatal = true end
      if opts.realm then fields.realm = opts.realm end
      if #blamed > 1 then
        local rest = {}
        for _, id in ipairs(others) do if id ~= m.id then rest[#rest + 1] = id end end
        fields.other_mods_in_stack = rest
      end
      local e = m:_new_event("error", fields, true, true)
      if e then
        e.severity = opts.severity or (opts.fatal and "critical" or "error")
        e.message = text
        local crumbs = self:_breadcrumbs(m)
        if crumbs then e.breadcrumbs = crumbs end
        if self:_crashes_allowed() then
          m:_enqueue(e, true)
          count = count + 1
        elseif self:needs_answer() and m.valid_key then
          held.mods[#held.mods + 1] = m.name
          held.events[#held.events + 1] = { key = m.key, event = json.encode(e) }
          count = count + 1
        end
      end
    end
  end
  if #held.events > 0 then self:_hold(held) end
  if opts.fatal then
    if self.session_active and self:_crashes_allowed() then
      local length = math.max(0, floor(self:now() - self.session_start))
      for _, id in ipairs(self.order) do
        local m = self.mods[id]
        local e = m:_new_event("session_end", nil, true)
        if e then
          e.length = length
          m:_enqueue(e, true)
        end
      end
      self.state.open_session = nil
      self.session_active = false
    end
    self:save_state()
    self:save_queue()
  end
  return count
end

-- Sending

function Hub:events_url(key) return (trim(self.server):gsub("/+$", "")) .. "/v2/" .. key .. "/events" end

-- final: a quit or crash; send everything at once and don't wait for timers
function Hub:flush(final)
  local now = self:now()
  for _, key in ipairs(self:_queue_keys()) do
    local q = self.queues[key]
    if #q.events > 0 and q.in_flight == 0 and (final or (now >= q.next_try and now >= q.paused_until)) then
      self:_send(key, q)
    end
  end
end

-- Forget the backoff and send on the next flush (the player just allowed sending)
function Hub:retry_now()
  for _, key in ipairs(self:_queue_keys()) do
    local q = self.queues[key]
    q.next_try, q.failures = 0, 0
  end
  self._since_flush = FLUSH_INTERVAL
end

function Hub:_send(key, q)
  local n = math.min(MAX_BATCH, #q.events)
  local batch = {}
  for i = 1, n do batch[i] = q.events[i] end
  q.in_flight = n
  local body = "[" .. concat(batch, ",") .. "]"
  local ok, err = pcall(self.host.post, self:events_url(key), body, function(code, text, headers)
    self:_on_sent(key, q, n, tonumber(code) or 0, text, headers)
  end)
  if not ok then
    q.in_flight = 0
    self:log("warning", "couldn't send: " .. tostring(err))
  end
end

local function retry_after_of(text, headers)
  local body = parse_json(text)
  if type(body) == "table" and body.rate_limited then return tonumber(body.retry_after) or 60 end
  if type(headers) == "table" then
    for k, v in pairs(headers) do
      if type(k) == "string" and k:lower() == "retry-after" then return tonumber(v) end
    end
  end
  return nil
end

function Hub:_on_sent(key, q, n, code, text, headers)
  q.in_flight = 0
  local now = self:now()
  if code == 200 or code == 400 or code == 413 or code == 401 or code == 403 or code == 404 or code == 422 then
    -- Delivered, or refused in a way a retry won't fix: either way these leave the queue
    local rest = {}
    for i = n + 1, #q.events do rest[#rest + 1] = q.events[i] end
    q.events = rest
    q.failures = 0
    q.next_try = 0
    if code == 200 then
      local wait = retry_after_of(text, headers)
      if wait and wait > 0 then
        q.paused_until = now + wait
        self:log("info", format("the server asked to wait %d seconds before sending more", wait))
      end
    elseif (code == 401 or code == 403 or code == 404) and not q.warned then
      q.warned = true
      self:log("warning", format("Rainbow refused mod key %s (%d). Copy it again from the mod's Keys & setup page.", key, code))
    elseif code == 400 then
      self:log("warning", "Rainbow rejected some events: " .. truncate(tostring(text or ""), 300))
    end
    self:save_queue()
    if code == 200 and #q.events > 0 and now >= q.paused_until then self:_send(key, q) end
  else
    -- Offline or a server error: keep them and try again later, waiting longer each time
    q.failures = q.failures + 1
    q.next_try = now + math.min(MAX_BACKOFF, FLUSH_INTERVAL * 2 ^ math.min(q.failures, 8))
  end
end

function Hub:_push(key, text)
  local q = self:_queue(key)
  if #q.events >= MAX_QUEUED_PER_MOD then
    remove(q.events, 1)
    if q.in_flight > 0 then q.in_flight = q.in_flight - 1 end
  end
  q.events[#q.events + 1] = text
end

-- ─── A registered mod ──────────────────────────────────────
-- What Rainbow.register returns. Everything here is safe to call any time: it never throws
-- into the mod's code and does nothing when the player hasn't allowed it.

local function clean_fields(fields, log)
  local out, n = {}, 0
  if type(fields) ~= "table" then return out end
  local keys = {}
  for k in pairs(fields) do keys[#keys + 1] = k end
  table.sort(keys, function(a, b) return tostring(a) < tostring(b) end)
  for _, k in ipairs(keys) do
    local v = fields[k]
    if n >= MAX_FIELDS then break end
    if type(k) == "string" and #k <= 64 and k:match("^[%w_]+$") then
      if type(v) == "string" then out[k], n = truncate(Core.scrub(v), MAX_FIELD_STRING), n + 1
      elseif type(v) == "boolean" then out[k], n = v, n + 1
      elseif is_number(v) then out[k], n = v, n + 1
      elseif type(v) == "table" and is_list(v) then
        local items = {}
        for _, item in ipairs(v) do
          if (type(item) == "string" or is_number(item)) and #items < 50 then items[#items + 1] = truncate(tostring(item), MAX_FIELD_STRING) end
        end
        if #items > 0 then out[k], n = items, n + 1 end
      elseif log then
        log("warning", format("field '%s' must be a string, number, boolean or list", k))
      end
    elseif log then
      log("warning", format("field name '%s' isn't [A-Za-z0-9_]{1,64}", tostring(k)))
    end
  end
  return out
end

-- crash_class: session and error events, which follow the crash report switch. Everything
-- else is usage and follows the usage switch (and the mod's own usage = false).
function Mod:_new_event(category, fields, crash_class, keep_typed)
  local hub = self.hub
  if not self.valid_key then return nil end
  if hub.host.sessions == false and (category == "user" or category == "session_end") then return nil end
  if crash_class then
    if not hub:_crashes_allowed() and not (category == "error" and hub:needs_answer()) then return nil end
  elseif not (self.usage and hub:_usage_allowed()) then
    return nil
  end
  local host = hub.host
  local d = {}
  if host.device then
    local ok, result = pcall(host.device)
    if ok and type(result) == "table" then d = result end
  end
  local e = {
    v = 2,
    category = category,
    event_uuid = hub:new_uuid(),
    user_id = hub.state.install_id,
    client_ts = floor(hub:now()),
    sdk_version = host.sdk_version,
    os_version = d.os_version or "unknown 0.0.0",
    manufacturer = d.manufacturer or "unknown",
    device = d.device or "unknown",
    platform = d.platform or "unknown",
    engine_version = d.engine_version,
    session_id = hub.session_id,
    session_num = hub.session_num,
    build = self.version,
    loader = host.loader,
    modpack_hash = hub.modpack_hash,
    -- Not columns: these land in the event's properties
    host_game = host.host_game,
    mod_id = self.id,
  }
  local function str(fn)
    if not fn then return nil end
    local ok, v = pcall(fn)
    if ok and v ~= nil and tostring(v) ~= "" then return truncate(tostring(v), 64) end
    return nil
  end
  e.host_game_version = str(host.host_game_version)
  e.loader_version = str(host.loader_version)
  local dev = self.development
  if dev == nil and host.development then
    local ok, v = pcall(host.development, self)
    dev = ok and v
  end
  if dev then e.environment = "development" end
  -- Without a hash (no SHA-256 in this Lua) every event carries the list and the server hashes it
  if self._sent_mods ~= hub.mods_signature or category == "user" or not hub.modpack_hash then
    e.mods = hub.mod_list
    self._sent_mods = hub.mods_signature
  end
  if category ~= "user" and category ~= "session_end" then
    local custom = {}
    for k, v in pairs(self.fields) do custom[k] = v end
    for k, v in pairs(clean_fields(fields, keep_typed and nil or host.log)) do custom[k] = v end
    if next(custom) ~= nil then e.custom_fields = custom end
  end
  return e
end

function Mod:_enqueue(e, skip_save)
  if not e then return false end
  local text = json.encode(e)
  self.hub:_push(self.key, text)
  if not skip_save then self.hub._dirty = true end
  return true
end

-- Is anything sent for this mod right now?
function Mod:enabled()
  return self.valid_key and self.hub:_crashes_allowed()
end

-- Fields sent with every usage event and error from this mod (e.g. { difficulty = "hard" })
function Mod:set_fields(fields)
  self.fields = clean_fields(fields, self.hub.host.log)
end

local function event_id_parts(id, max_parts)
  local parts = {}
  for part in tostring(id or ""):gmatch("[^:]+") do
    part = trim(part)
    if part ~= "" then parts[#parts + 1] = truncate(part, 64) end
  end
  if #parts == 0 or #parts > max_parts then return nil end
  return concat(parts, ":")
end

-- rb:event("config:hard_mode", 1) or rb:event("joker:bought", { joker = "j_blueprint" })
-- A design event: up to five colon-separated parts, an optional number, optional fields.
function Mod:event(id, value, fields)
  if type(value) == "table" and fields == nil then value, fields = nil, value end
  local event_id = event_id_parts(id, 5)
  if not event_id then
    self.hub:log("warning", format("%s: event id '%s' needs 1 to 5 parts separated by ':'", self.id, tostring(id)))
    return false
  end
  local e = self:_new_event("design", fields)
  if not e then return false end
  e.event_id = event_id
  if is_number(value) then e.value = value end
  return self:_enqueue(e)
end
Mod.design = Mod.event

-- rb:track("run_end", { ante = 8, won = true }): a named event with typed properties
function Mod:track(name, properties)
  name = tostring(name or "")
  if not name:match("^[a-z][a-z0-9_]*$") or #name > 64 then
    self.hub:log("warning", format("%s: event name '%s' must be lowercase letters, digits and _", self.id, name))
    return false
  end
  local e = self:_new_event("event", properties)
  if not e then return false end
  e.event_id = name
  return self:_enqueue(e)
end

-- rb:progression("start", "ante1") ... rb:progression("complete", "ante1", nil, nil, 1200)
function Mod:progression(status, p1, p2, p3, score)
  local s = PROGRESSION[tostring(status or ""):lower()]
  if not s or p1 == nil then
    self.hub:log("warning", format("%s: progression needs \"start\", \"complete\" or \"fail\" and at least one name", self.id))
    return false
  end
  local parts = { s }
  for _, p in ipairs({ p1, p2, p3 }) do
    if p == nil or tostring(p) == "" then break end
    parts[#parts + 1] = truncate(trim(tostring(p):gsub(":", "_")), 64)
  end
  local e = self:_new_event("progression")
  if not e then return false end
  e.event_id = concat(parts, ":")
  if is_number(score) and s ~= "Start" then e.score = floor(score) end
  return self:_enqueue(e)
end

-- rb:breadcrumb("Opened the shop"): kept for this mod's next error, never sent on its own
function Mod:breadcrumb(text, category)
  text = trim(tostring(text or ""))
  if text == "" then return end
  if #self._notes >= MAX_NOTE_CRUMBS then remove(self._notes, 1) end
  insert(self._notes, { type = "custom", level = "info", message = truncate(Core.scrub(text), 500), category = category and truncate(tostring(category), 64) or nil, at = self.hub:now() })
end

local function current_traceback(level)
  if type(debug) == "table" and type(debug.traceback) == "function" then
    local ok, tb = pcall(debug.traceback, "", level or 3)
    if ok and type(tb) == "string" then return (tb:gsub("^\n", "")) end
  end
  return ""
end
Core.current_traceback = current_traceback

-- rb:error("Couldn't read the save", "warning"): an error the mod caught itself
function Mod:error(message, severity)
  severity = tostring(severity or "error"):lower()
  if not SEVERITIES[severity] then severity = "error" end
  return self.hub:report_error(tostring(message or "error"), current_traceback(3), { mod = self, severity = severity }) > 0
end

-- rb:guard(fn): the same function, but an error in it is reported to this mod and raised again
-- so the loader still shows it as usual
function Mod:guard(fn)
  local mod = self
  return function(...)
    local args, n = { ... }, select("#", ...)
    local traceback
    local function pack(...) return { n = select("#", ...), ... } end
    local results = pack(xpcall(function() return fn(unpack(args, 1, n)) end, function(err)
      traceback = current_traceback(2)
      return err
    end))
    if results[1] then return unpack(results, 2, results.n) end
    local err = results[2]
    pcall(function()
      mod.hub:report_error(tostring(err), traceback, { mod = mod })
    end)
    error(err, 0)
  end
end

-- rb:pcall(fn, ...): like pcall, reporting the error to this mod
function Mod:pcall(fn, ...)
  local ok, result = pcall(self:guard(fn), ...)
  if ok then return true, result end
  return false, result
end

-- ─── File relay ────────────────────────────────────────────
-- For Lua that can't make web requests itself (Script Extender in Baldur's Gate 3, UE4SS in
-- Hogwarts Legacy). The adapter's post() writes one request file per channel; Rainbow's small
-- native helper (sdk/mods/lua/relay) sends it and writes the answer beside it. One request per
-- channel at a time; the rest wait here. Both files are plain text:
--
--   <channel>.request              <channel>.response
--   RAINBOW-RELAY 1                RAINBOW-RELAY 1
--   id: 17                         id: 17
--   key: rbm_...                   status: 200
--   length: 1234                   retry-after: 30
--   (blank line)                   (blank line)
--   [json batch]                   [server reply]
--
-- The helper only ever sends to the Rainbow server in its own settings, at /v2/<key>/events,
-- so a mod can't use it to reach anywhere else. No answer within `timeout` seconds (the helper
-- isn't installed, or the player hasn't seen the notice yet) counts as offline: the core keeps
-- the events and tries again later.
--   relay = Core.file_relay{ read = fn(name), write = fn(name, text), now = fn, channel = "x",
--                            timeout = 30 }
--   relay.post(url, body, done)  -- a host.post for Core.new_hub
--   relay:poll()                 -- call often (every tick is fine): reads the answer

local RELAY_MAGIC = "RAINBOW-RELAY 1"

function Core.parse_relay(text)
  if type(text) ~= "string" or sub(text, 1, #RELAY_MAGIC) ~= RELAY_MAGIC then return nil end
  local head_end, body_start = text:find("\r?\n\r?\n")
  local head = head_end and sub(text, 1, head_end - 1) or text
  local fields = {}
  for line in head:gmatch("[^\r\n]+") do
    local k, v = line:match("^([%w%-_]+):%s*(.-)%s*$")
    if k then fields[k:lower()] = v end
  end
  fields.body = body_start and sub(text, body_start + 1) or ""
  return fields
end

function Core.file_relay(opts)
  local relay = { queue = {}, current = nil, seq = 0, channel = tostring(opts.channel or "rainbow"):gsub("[^%w%-_]", "_") }
  local timeout = opts.timeout or 30
  local request_name = relay.channel .. ".request"
  local response_name = relay.channel .. ".response"
  -- Ids must never repeat across game launches, or the helper would take a new request for one it
  -- already answered. opts.token (or relay.token, set later) should be random: hub:new_uuid().
  local base = tostring(floor(tonumber(opts.now()) or 0))
  relay.token = opts.token

  local function send_next()
    if relay.current or #relay.queue == 0 then return end
    local r = remove(relay.queue, 1)
    relay.seq = relay.seq + 1
    r.id = (relay.token and (tostring(relay.token):gsub("[^%w]", ""):sub(1, 16) .. "-") or "") .. base .. "-" .. relay.seq
    r.sent_at = opts.now()
    local text = RELAY_MAGIC .. "\nid: " .. r.id .. "\nkey: " .. r.key .. "\nlength: " .. #r.body .. "\n\n" .. r.body
    local ok, err = pcall(opts.write, request_name, text)
    if not ok then return r.done(0, tostring(err), {}) end
    relay.current = r
  end

  function relay.post(url, body, done)
    local key = tostring(url):match("/v2/(rbm_%x+)/events$")
    if not key then return done(0, "the relay only sends events for mod keys", {}) end
    relay.queue[#relay.queue + 1] = { key = key, body = body, done = done }
    send_next()
  end

  function relay:poll()
    local r = relay.current
    if not r then return send_next() end
    local ok, text = pcall(opts.read, response_name)
    local answer = ok and Core.parse_relay(text) or nil
    if answer and answer.id == r.id then
      relay.current = nil
      local headers = {}
      if answer["retry-after"] then headers["Retry-After"] = answer["retry-after"] end
      relay.answered_at = opts.now()
      r.done(tonumber(answer.status) or 0, answer.body, headers)
      return send_next()
    end
    if opts.now() - r.sent_at >= timeout then
      relay.current = nil
      relay.timed_out = (relay.timed_out or 0) + 1
      r.done(0, "no answer from Rainbow's helper", {})
      return send_next()
    end
  end

  -- True once the helper has answered anything this session
  function relay:working() return relay.answered_at ~= nil end

  return relay
end

return Core

--[[
MIT License

Copyright (c) 2026 Chroma Golem Inc.

Permission is hereby granted, free of charge, to any person obtaining a copy of this software and
associated documentation files (the "Software"), to deal in the Software without restriction,
including without limitation the rights to use, copy, modify, merge, publish, distribute,
sublicense, and/or sell copies of the Software, and to permit persons to whom the Software is
furnished to do so, subject to the following conditions:

The above copyright notice and this permission notice shall be included in all copies or
substantial portions of the Software.

THE SOFTWARE IS PROVIDED "AS IS", WITHOUT WARRANTY OF ANY KIND, EXPRESS OR IMPLIED, INCLUDING BUT
NOT LIMITED TO THE WARRANTIES OF MERCHANTABILITY, FITNESS FOR A PARTICULAR PURPOSE AND
NONINFRINGEMENT. IN NO EVENT SHALL THE AUTHORS OR COPYRIGHT HOLDERS BE LIABLE FOR ANY CLAIM, DAMAGES
OR OTHER LIABILITY, WHETHER IN AN ACTION OF CONTRACT, TORT OR OTHERWISE, ARISING FROM, OUT OF OR IN
CONNECTION WITH THE SOFTWARE OR THE USE OR OTHER DEALINGS IN THE SOFTWARE.
]]
