-- A small test harness for the Lua mod libraries: plain LuaJIT (or Lua 5.1), no dependencies.

local lib = { passed = 0, failed = 0, current = nil }

local root = (arg and arg[0] or ""):match("^(.*)/tests/[^/]+$") or "."
lib.root = root
package.path = root .. "/core/?.lua;" .. root .. "/tests/?.lua;" .. package.path

function lib.test(name, fn)
  lib.current = name
  local ok, err = xpcall(fn, debug.traceback)
  if ok then
    lib.passed = lib.passed + 1
  else
    lib.failed = lib.failed + 1
    io.stderr:write("FAIL " .. name .. "\n  " .. tostring(err):gsub("\n", "\n  ") .. "\n")
  end
end

local function show(v)
  if type(v) == "string" then return string.format("%q", v) end
  return tostring(v)
end

function lib.eq(actual, expected, what)
  if actual ~= expected then
    error((what and (what .. ": ") or "") .. "expected " .. show(expected) .. ", got " .. show(actual), 2)
  end
end

function lib.ok(value, what)
  if not value then error("expected true: " .. tostring(what), 2) end
end

function lib.contains(haystack, needle, what)
  if not tostring(haystack):find(needle, 1, true) then
    error((what and (what .. ": ") or "") .. "expected " .. show(haystack) .. " to contain " .. show(needle), 2)
  end
end

function lib.finish(label)
  print(string.format("%s: %d passed, %d failed", label, lib.passed, lib.failed))
  os.exit(lib.failed == 0 and 0 or 1)
end

lib.KEY_A = "rbm_" .. string.rep("a", 32)
lib.KEY_B = "rbm_" .. string.rep("b", 32)

-- A host for the core with files and requests in memory and a clock the test moves
function lib.fake_host(overrides)
  local h = {
    files = {}, posts = {}, logs = {}, t = 1000000,
    sdk_version = "rainbow-test 0.1.0", loader = "testloader", host_game = "testgame",
  }
  h.store = {
    read = function(name) return h.files[name] end,
    write = function(name, text) h.files[name] = text end,
  }
  h.post = function(url, body, done) h.posts[#h.posts + 1] = { url = url, body = body, done = done } end
  h.now = function() return h.t end
  h.log = function(level, message) h.logs[#h.logs + 1] = level .. " " .. message end
  h.device = function() return { platform = "windows", os_version = "windows 0.0.0", engine_version = "test 1.0" } end
  h.mods = function() return { { id = "OtherMod", version = "2.0" } } end
  h.host_game_version = function() return "1.0.1" end
  h.loader_version = function() return "9.9" end
  local seed = 0
  h.random = function(a, b) seed = (seed * 1103515245 + 12345) % 2147483648 return a + seed % (b - a + 1) end
  for k, v in pairs(overrides or {}) do h[k] = v end
  return h
end

-- Every event in every request so far, decoded, oldest first
function lib.sent(host, Core)
  local out = {}
  for _, p in ipairs(host.posts) do
    for _, e in ipairs(Core.json.decode(p.body)) do
      e._url = p.url
      out[#out + 1] = e
    end
  end
  return out
end

-- Answers every open request with code (default 200)
function lib.answer(host, code, text, headers)
  local open = host.posts
  host.posts = {}
  host.answered = host.answered or {}
  for _, p in ipairs(open) do
    host.answered[#host.answered + 1] = p
    p.done(code or 200, text or "{}", headers or {})
  end
  return open
end

function lib.of(events, category)
  local out = {}
  for _, e in ipairs(events) do if e.category == category then out[#out + 1] = e end end
  return out
end

return lib
