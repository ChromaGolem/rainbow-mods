package crash

import (
	"bufio"
	"crypto/sha256"
	"encoding/hex"
	"path"
	"regexp"
	"strconv"
	"strings"
	"time"
)

// Cobb's Crash Logger and the forks players use today (Yvile's Crash Logger
// for New Vegas, FO3 Crash Logger, Crash Logger Improved for Oblivion) write
// CrashLogger.log next to the game's exe at every launch; it only has crash
// sections when the game crashed. Their layout (Yvile's 5.x):
//
//	<name> version 5.17 at 2026-12-18 20:15:03
//	Exception: EXCEPTION_ACCESS_VIOLATION (C0000005)
//	Calltrace:
//	    0x0012F7A8 |                    MyMod (0x10001234) | MyMod::Tick+0x14       | src.cpp:12
//	Registry:
//	 eax | 0x0A1B2C3D | ...dereference info, often naming forms and their plugins
//	Stack:
//	  00 | 0x10001234 | ...
//	Module bases:
//	 0x00400000 - 0x00FDF000 | 11.87 MiB | FalloutNV | 1.4.0.525 | C:/Games/Fallout New Vegas/FalloutNV.exe
//	Mods:
//	 000 |    00   | FalloutNV.esm | ...
//
// Calltrace offsets are rebased: modules other than the exe are shown as if
// loaded at 0x10000000, the exe at its own base 0x00400000. Registry and
// stack values are raw addresses, resolved against the module bases.

var (
	cobbHeader    = regexp.MustCompile(`version (\d[\w.]*) at (\d{4})-(\d{2})-(\d{2}) (\d{2}):(\d{2}):(\d{2})`)
	cobbException = regexp.MustCompile(`^Exception: (\S+)(?: \(([0-9A-Fa-f]{8})\))?`)
	cobbCall      = regexp.MustCompile(`^\s*0x[0-9A-Fa-f]{8} \|\s*(.+?) \(0x([0-9A-Fa-f]{8})\) \|\s*([^|]*?)\s*(?:\||$)`)
	cobbValue     = regexp.MustCompile(`^\s*[0-9A-Za-z]{2,3} \| 0x([0-9A-Fa-f]{8}) \|`)
	cobbModule    = regexp.MustCompile(`^\s*0x([0-9A-Fa-f]{8}) - 0x([0-9A-Fa-f]{8}) \|[^|]*\|\s*([^|]*?)\s*\|\s*([^|]*?)\s*\|\s*(.+?)\s*$`)
	cobbDataFile  = regexp.MustCompile(`(?i)\.(?:esm|esp|esl)$`)
	cobbLoader    = regexp.MustCompile(`(?i)^(nvse|fose|obse)_\d`)
)

type cobbRange struct {
	base, end uint64
	file      string // "MyMod.dll"
}

// ParseCobbLog reads a CrashLogger.log (or a copy kept in "Crash Logs").
// game is the game it was found for, used when the module list doesn't say.
func ParseCobbLog(file string, content []byte, game string) (*Report, error) {
	sum := sha256.Sum256(content)
	r := &Report{File: file, Fingerprint: hex.EncodeToString(sum[:8]), Source: "Crash Logger"}

	type frame struct {
		module   string
		offset   uint64
		function string
	}
	var calls []frame
	var values []uint64
	var refLines []string
	var ranges []cobbRange
	section := ""

	scanner := bufio.NewScanner(strings.NewReader(string(content)))
	scanner.Buffer(make([]byte, 1024*1024), 1024*1024)
	first := true
	for scanner.Scan() {
		line := strings.TrimRight(scanner.Text(), "\r")
		trimmed := strings.TrimSpace(line)
		if trimmed == "" {
			continue
		}
		if first {
			first = false
			if m := cobbHeader.FindStringSubmatch(trimmed); m != nil {
				r.Source = "Crash Logger " + m[1]
				n := make([]int, 6)
				for i := range n {
					n[i], _ = strconv.Atoi(m[i+2])
				}
				r.Time = time.Date(n[0], time.Month(n[1]), n[2], n[3], n[4], n[5], 0, time.Local)
				continue
			}
		}
		if m := cobbException.FindStringSubmatch(trimmed); m != nil && r.Exception == "" {
			r.Exception = m[1]
			if r.Exception == "Unknown" && m[2] != "" {
				r.Exception = "0x" + strings.ToUpper(m[2])
			}
			section = ""
			continue
		}
		// Section headers: an unindented "Name:" line
		if line == trimmed && strings.HasSuffix(trimmed, ":") && !strings.Contains(trimmed, "|") && len(trimmed) < 48 {
			section = strings.ToLower(strings.TrimSuffix(trimmed, ":"))
			continue
		}
		switch {
		case section == "calltrace":
			if m := cobbCall.FindStringSubmatch(line); m != nil {
				module := strings.TrimSpace(m[1])
				if strings.Contains(module, "_o)/") { // "-\(°_o)/-": no module there
					continue
				}
				calls = append(calls, frame{module, hexNumber(m[2]), strings.TrimSpace(m[3])})
			}
		case section == "registry" || section == "stack":
			if m := cobbValue.FindStringSubmatch(line); m != nil {
				values = append(values, hexNumber(m[1]))
			}
			refLines = append(refLines, trimmed)
		case strings.HasPrefix(section, "module bases"):
			if m := cobbModule.FindStringSubmatch(line); m != nil {
				p := strings.ReplaceAll(m[5], "\\", "/")
				name := path.Base(p)
				ranges = append(ranges, cobbRange{hexNumber(m[1]), hexNumber(m[2]), name})
				lower := strings.ToLower(p)
				switch {
				case strings.HasSuffix(strings.ToLower(name), ".exe") && r.GameVersion == "":
					if g, loader := cobbGame(name); g != "" {
						r.Game, r.Loader = g, loader
						r.GameVersion = m[4]
					}
				case strings.Contains(lower, "se/plugins/"): // nvse/plugins, fose/plugins, obse/plugins
					r.NativePlugins = append(r.NativePlugins, LoadedFile{Name: name, Version: m[4]})
				case cobbLoader.MatchString(name):
					r.LoaderVersion = m[4]
				}
			}
		case section == "mods":
			for _, field := range strings.Split(line, "|") {
				if f := strings.TrimSpace(field); cobbDataFile.MatchString(f) {
					r.DataPlugins = append(r.DataPlugins, LoadedFile{Name: f})
					break
				}
			}
		}
	}
	if err := scanner.Err(); err != nil {
		return nil, err
	}
	// A session that didn't crash leaves only the header
	if r.Exception == "" || len(calls) == 0 && len(values) == 0 {
		return nil, ErrNotACrashLog
	}
	if r.Game == "" {
		r.Game = game
		_, r.Loader = cobbGame(map[string]string{"falloutnv": "FalloutNV.exe", "fallout3": "Fallout3.exe", "oblivion": "Oblivion.exe"}[game])
	}

	fileFor := func(module string) string {
		lower := strings.ToLower(module)
		for _, rg := range ranges {
			stem := strings.ToLower(strings.TrimSuffix(rg.file, path.Ext(rg.file)))
			if lower == stem || lower == strings.ToLower(rg.file) {
				return rg.file
			}
		}
		if path.Ext(lower) == ".dll" || path.Ext(lower) == ".exe" {
			return module
		}
		if _, loader := cobbGame(module + ".exe"); loader != "" {
			return module + ".exe"
		}
		return module + ".dll"
	}
	for _, c := range calls {
		name := fileFor(c.module)
		off := c.offset
		if strings.HasSuffix(strings.ToLower(name), ".exe") {
			if off >= 0x400000 {
				off -= 0x400000
			}
		} else if off >= 0x10000000 {
			off -= 0x10000000
		}
		r.CallStack = append(r.CallStack, Frame{Module: name, Offset: off, Function: c.function})
	}
	if len(r.CallStack) > 0 {
		r.Address = r.CallStack[0]
	}
	// Code addresses among the register and stack values: return-address candidates
	for _, v := range values {
		for _, rg := range ranges {
			if v >= rg.base && v < rg.end {
				f := Frame{Module: rg.file, Offset: v - rg.base}
				if !containsFrame(r.Stack, f) {
					r.Stack = append(r.Stack, f)
				}
				break
			}
		}
	}
	if r.Address.Module == "" && len(r.Stack) > 0 {
		r.Address = r.Stack[0]
	}
	// Forms in the registers and on the stack name the plugin they came from
	for _, l := range refLines {
		lower := strings.ToLower(l)
		for _, p := range r.DataPlugins {
			if containsName(lower, strings.ToLower(p.Name)) {
				r.addPluginRef(p.Name)
			}
		}
	}
	return r, nil
}

// cobbGame maps the game's exe to its key and script extender.
func cobbGame(exe string) (string, string) {
	switch strings.ToLower(exe) {
	case "falloutnv.exe":
		return "falloutnv", "nvse"
	case "fallout3.exe":
		return "fallout3", "fose"
	case "oblivion.exe":
		return "oblivion", "obse"
	}
	return "", ""
}

func containsFrame(frames []Frame, f Frame) bool {
	for _, have := range frames {
		if strings.EqualFold(have.Module, f.Module) && have.Offset == f.Offset {
			return true
		}
	}
	return false
}

// containsName finds name in text where it isn't the tail of a longer name
// ("Mod.esp" inside "MyMod.esp").
func containsName(text, name string) bool {
	for i := 0; ; {
		j := strings.Index(text[i:], name)
		if j < 0 {
			return false
		}
		at := i + j
		if at == 0 {
			return true
		}
		c := text[at-1]
		if !(c >= 'a' && c <= 'z' || c >= '0' && c <= '9' || c == '_' || c == '-') {
			return true
		}
		i = at + 1
	}
}

// addPluginRef records a data plugin whose records were in use, once.
func (r *Report) addPluginRef(name string) {
	for _, have := range r.PluginRefs {
		if strings.EqualFold(have, name) {
			return
		}
	}
	r.PluginRefs = append(r.PluginRefs, name)
}
