package crash

import (
	"bufio"
	"crypto/sha256"
	"encoding/hex"
	"errors"
	"path/filepath"
	"regexp"
	"strconv"
	"strings"
	"time"
)

// Crash Logger SSE/AE/VR (Skyrim), Buffout 4 (Fallout 4) and Trainwreck
// (Starfield, which the other two grew out of) write the same kind of log: a
// header naming the game and logger, the exception, a probable call stack,
// registers, a stack dump, then the loaded modules, script extender plugins
// and (except Trainwreck) the load order. Crash Logger 1.20+ merges the call
// stack and stack scan into "CALL STACK ([P]robable / [S]tack scan)".

var (
	gameLine      = regexp.MustCompile(`^(Skyrim SSE|Skyrim VR|Skyrim|Fallout 4 VR|Fallout 4|Starfield)\s+v(\S+)`)
	loggerLine    = regexp.MustCompile(`^(.+?)\s+v(\d[\w.\-]*)`)
	exceptionLine = regexp.MustCompile(`^Unhandled exception "([^"]+)" at 0x[0-9A-Fa-f]+(?:\s+([^\s()][^()\t]*?)\+([0-9A-Fa-f]+))?(?:\s|$)`)
	callLine      = regexp.MustCompile(`^\s*\[\s*\d+\](?:\s*\[([PS])\])?\s+0x[0-9A-Fa-f]+\s+([^\s()][^()\t]*?)\+([0-9A-Fa-f]+)(?:\s+->\s+(\S+))?`)
	pointerLine   = regexp.MustCompile(`\(void\* -> ([^\s()][^()\t]*?)\+([0-9A-Fa-f]+)`)
	moduleOffset  = regexp.MustCompile(`(?i)([^\s()"'\\/|]+\.(?:exe|dll))\+(?:0x)?([0-9A-F]+)\b`)
	fileRef       = regexp.MustCompile(`File: "([^"]+)"`)
	modifiedBy    = regexp.MustCompile(`Modified by: (.+)$`)
	pluginName    = regexp.MustCompile(`(?i)[^\\/:"<>|*?]+?\.(?:esp|esm|esl)\b`)
	loadOrderLine = regexp.MustCompile(`^\s*\[[0-9A-Fa-f: ]+\]\s+(.+?)\s*$`)
	dllLine       = regexp.MustCompile(`^\s+(\S.*?)(?:\s+v(\d\S*))?\s*$`)
	fileTime      = regexp.MustCompile(`(\d{4})-(\d{2})-(\d{2})-(\d{2})-(\d{2})-(\d{2})`)
)

// ErrNotACrashLog is returned for files that aren't a crash log the reporter
// reads, or a crash logger's file from a session that didn't crash.
var ErrNotACrashLog = errors.New("not a crash log")

// ParseCrashLog reads a Crash Logger SSE/AE/VR, Buffout 4 or Trainwreck log.
func ParseCrashLog(path string, content []byte) (*Report, error) {
	sum := sha256.Sum256(content)
	r := &Report{File: path, Fingerprint: hex.EncodeToString(sum[:8])}
	if m := fileTime.FindStringSubmatch(filepath.Base(path)); m != nil {
		n := make([]int, 6)
		for i := range n {
			n[i], _ = strconv.Atoi(m[i+1])
		}
		r.Time = time.Date(n[0], time.Month(n[1]), n[2], n[3], n[4], n[5], 0, time.Local)
	}

	section := ""
	header := 0
	scanner := bufio.NewScanner(strings.NewReader(string(content)))
	scanner.Buffer(make([]byte, 1024*1024), 1024*1024)
	for scanner.Scan() {
		line := strings.TrimRight(scanner.Text(), "\r")
		trimmed := strings.TrimSpace(line)
		if trimmed == "" {
			continue
		}

		// The first two lines: game and version, then the crash logger
		if header < 2 && section == "" {
			header++
			if header == 1 {
				m := gameLine.FindStringSubmatch(trimmed)
				if m == nil {
					return nil, ErrNotACrashLog
				}
				r.Game, r.Loader = gameKey(m[1])
				r.GameVersion = m[2]
				continue
			}
			if m := loggerLine.FindStringSubmatch(trimmed); m != nil && !strings.HasPrefix(trimmed, "Unhandled") {
				r.Source = m[1] + " " + loggerVersion(m[2])
				continue
			}
		}

		if m := exceptionLine.FindStringSubmatch(trimmed); m != nil {
			r.Exception = m[1]
			if m[2] != "" {
				r.Address = Frame{Module: m[2], Offset: hexNumber(m[3])}
			}
			continue
		}

		// Section headers are unindented "NAME:" lines
		if line == trimmed && strings.HasPrefix(trimmed, "CALL STACK (") && strings.HasSuffix(trimmed, ":") {
			section = "PROBABLE CALL STACK" // Crash Logger 1.20+: [P]robable and [S]tack scan lines together
			continue
		}
		if line == trimmed && strings.HasSuffix(trimmed, ":") && strings.ToUpper(trimmed) == trimmed {
			section = strings.TrimSuffix(trimmed, ":")
			continue
		}

		switch {
		case section == "SYSTEM SPECS":
			if v, ok := strings.CutPrefix(trimmed, "OS:"); ok {
				r.OS = strings.TrimSpace(v)
			} else if v, ok := strings.CutPrefix(trimmed, "GPU #1:"); ok {
				r.GPU = strings.TrimSpace(v)
			}
		case section == "PROBABLE CALL STACK":
			if m := callLine.FindStringSubmatch(line); m != nil {
				f := Frame{Module: m[2], Offset: hexNumber(m[3]), Function: m[4]}
				if m[1] == "S" {
					f.Function = ""
					r.Stack = append(r.Stack, f)
				} else {
					r.CallStack = append(r.CallStack, f)
				}
			}
		case section == "REGISTERS" || section == "STACK" || section == "POSSIBLE RELEVANT OBJECTS":
			if section == "STACK" {
				if m := pointerLine.FindStringSubmatch(line); m != nil {
					r.Stack = append(r.Stack, Frame{Module: m[1], Offset: hexNumber(m[2])})
				} else if m := moduleOffset.FindStringSubmatch(line); m != nil {
					r.Stack = append(r.Stack, Frame{Module: m[1], Offset: hexNumber(m[2])})
				}
			}
			r.addPluginRefs(line)
		case strings.HasSuffix(section, "SE PLUGINS") || section == "SCRIPT EXTENDER PLUGINS": // SKSE / F4SE PLUGINS, Trainwreck's
			if m := dllLine.FindStringSubmatch(line); m != nil {
				r.NativePlugins = append(r.NativePlugins, LoadedFile{Name: m[1], Version: m[2]})
			}
		case section == "PLUGINS":
			if m := loadOrderLine.FindStringSubmatch(line); m != nil {
				r.DataPlugins = append(r.DataPlugins, LoadedFile{Name: m[1]})
			}
		}
	}
	if err := scanner.Err(); err != nil {
		return nil, err
	}
	if r.Game == "" || r.Exception == "" {
		return nil, ErrNotACrashLog
	}
	if r.Address.Module == "" && len(r.CallStack) > 0 {
		r.Address = Frame{Module: r.CallStack[0].Module, Offset: r.CallStack[0].Offset}
	}
	if len(r.CallStack) > 0 && r.CallStack[0].Module == r.Address.Module && r.CallStack[0].Offset == r.Address.Offset {
		r.Address.Function = r.CallStack[0].Function
	}
	return r, nil
}

func (r *Report) addPluginRefs(line string) {
	var names []string
	if m := fileRef.FindStringSubmatch(line); m != nil {
		names = append(names, m[1])
	}
	// "Modified by: Skyrim.esm -> Update.esm -> MyMod.esp": the last one's
	// version of the record is the one the game was using
	if m := modifiedBy.FindStringSubmatch(line); m != nil {
		if chain := pluginName.FindAllString(m[1], -1); len(chain) > 0 {
			names = append(names, strings.TrimLeft(chain[len(chain)-1], " >-"))
		}
	}
	for _, name := range names {
		name = strings.TrimSpace(name)
		if name == "" || !pluginName.MatchString(name) {
			continue
		}
		dup := false
		for _, have := range r.PluginRefs {
			if strings.EqualFold(have, name) {
				dup = true
				break
			}
		}
		if !dup {
			r.PluginRefs = append(r.PluginRefs, name)
		}
	}
}

// gameKey maps the log's first line to a game key and its script extender.
func gameKey(name string) (string, string) {
	switch name {
	case "Skyrim VR":
		return "skyrimvr", "skse"
	case "Skyrim SSE", "Skyrim":
		return "skyrimse", "skse"
	case "Fallout 4 VR":
		return "fallout4vr", "f4se"
	case "Starfield":
		return "starfield", "sfse"
	default:
		return "fallout4", "f4se"
	}
}

// "1-14-1-0" (Crash Logger's style) is "1.14.1"; "1.26.2" stays.
func loggerVersion(v string) string {
	v = strings.ReplaceAll(v, "-", ".")
	parts := strings.Split(v, ".")
	for len(parts) > 3 && parts[len(parts)-1] == "0" {
		parts = parts[:len(parts)-1]
	}
	return strings.Join(parts, ".")
}

func hexNumber(s string) uint64 {
	n, _ := strconv.ParseUint(s, 16, 64)
	return n
}
