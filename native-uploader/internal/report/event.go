// Package report turns an attributed crash into the collector's error events
// and sends them.
package report

import (
	"crypto/sha256"
	"encoding/hex"
	"fmt"
	"sort"
	"strings"
	"time"

	"github.com/ChromaGolem/rainbow-mods/native-uploader/internal/crash"
	"github.com/ChromaGolem/rainbow-mods/native-uploader/internal/mods"
)

// Version is this reporter's version.
const Version = "0.2.0"

// SDKVersion is what every event sends as sdk_version.
const SDKVersion = "rainbow-native-uploader " + Version

const (
	maxMessage     = 8000
	maxMods        = 500
	maxBreadcrumbs = 50
	maxFrames      = 32
)

// Mod is one entry of the loaded mod list.
type Mod struct {
	ID      string `json:"id"`
	Version string `json:"version"`
}

// Context is what the reporter knows about the install, not the crash.
type Context struct {
	InstallID   string // random per game install, never derived from the player
	HostGame    string // the server's mod host key: "skyrim", "fallout-4", "starfield", "fallout-new-vegas", "oblivion", ...
	Development bool   // the mod author's own machine
}

// Event is one collector event, as JSON.
type Event map[string]any

// ModList is every loaded native and data plugin, capped at the server's 500.
func ModList(r *crash.Report) []Mod {
	var list []Mod
	seen := map[string]bool{}
	add := func(id, version string) {
		id = clip(strings.TrimSpace(id), 128)
		if id == "" || seen[strings.ToLower(id)] || len(list) >= maxMods {
			return
		}
		seen[strings.ToLower(id)] = true
		list = append(list, Mod{ID: id, Version: clip(version, 64)})
	}
	for _, p := range r.NativePlugins {
		add(p.Name, p.Version)
	}
	for _, p := range r.DataPlugins {
		add(p.Name, p.Version)
	}
	return list
}

// ModpackHash is the contract's hash: the first 16 hex characters of SHA-256
// over sorted, de-duplicated "lowercase id@version" lines joined by "\n".
func ModpackHash(list []Mod) string {
	if len(list) == 0 {
		return ""
	}
	seen := map[string]bool{}
	var lines []string
	for _, m := range list {
		line := strings.ToLower(m.ID) + "@" + m.Version
		if !seen[line] {
			seen[line] = true
			lines = append(lines, line)
		}
	}
	sort.Strings(lines)
	sum := sha256.Sum256([]byte(strings.Join(lines, "\n")))
	return hex.EncodeToString(sum[:])[:16]
}

// Build makes the error event for one mod's share of a crash.
func Build(r *crash.Report, a mods.Attribution, ctx Context, now time.Time) Event {
	when := r.Time
	if when.IsZero() || when.After(now) {
		when = now
	}
	list := ModList(r)
	osVersion := "windows"
	if v := r.WindowsVersion(); v != "" {
		osVersion += " " + v
	}

	e := Event{
		"v":                 2,
		"category":          "error",
		"event_uuid":        stableUUID(ctx.InstallID, r.Fingerprint, "event", strings.ToLower(a.Mod.ID)),
		"user_id":           ctx.InstallID,
		"session_id":        stableUUID(ctx.InstallID, r.Fingerprint, "session"),
		"session_num":       1,
		"client_ts":         when.Unix(),
		"sdk_version":       SDKVersion,
		"platform":          "windows",
		"os_version":        osVersion,
		"manufacturer":      "unknown",
		"device":            "unknown",
		"build":             clip(a.Mod.Version, 64),
		"severity":          "critical",
		"message":           Message(r, a),
		"crash":             map[string]any{"kind": "crash", "detected": "next_launch"},
		"host_game":         ctx.HostGame,
		"mod_id":            a.Mod.ID,
		"host_game_version": clip(r.GameVersion, 64),
		"loader":            r.Loader,
		"loader_version":    clip(r.LoaderVersion, 64),
		"modpack_hash":      ModpackHash(list),
		"custom_fields":     customFields(r, a),
	}
	if len(list) > 0 {
		e["mods"] = list
	}
	if ctx.Development {
		e["environment"] = "development"
	}
	if crumbs := breadcrumbs(a.Log); len(crumbs) > 0 {
		e["breadcrumbs"] = crumbs
	}
	for _, k := range []string{"build", "host_game_version", "loader_version", "modpack_hash"} {
		if e[k] == "" {
			delete(e, k)
		}
	}
	return e
}

// Message is what the Errors page groups by: the first line says what
// happened and where, the second how the mod was involved, then the stack.
func Message(r *crash.Report, a mods.Attribution) string {
	var b strings.Builder
	exception := r.Exception
	if exception == "" {
		exception = "the game crashed"
	}
	switch a.Evidence {
	case mods.CrashedIn:
		fmt.Fprintf(&b, "Crash: %s in %s", exception, siteOf(a.Frames[0]))
	case mods.CallStack, mods.OnStack:
		fmt.Fprintf(&b, "Crash: %s at %s\nvia %s", exception, siteOf(r.Address), siteOf(a.Frames[0]))
	default:
		fmt.Fprintf(&b, "Crash: %s at %s\nwith %s records in use", exception, siteOf(r.Address), strings.Join(a.Plugins, ", "))
	}
	frames, label := r.CallStack, "Call stack"
	if len(frames) == 0 {
		frames, label = r.Stack, "Return addresses on the stack (scanned, may include stale entries)"
	}
	if len(frames) > 0 {
		fmt.Fprintf(&b, "\n\n%s:", label)
		for i, f := range frames {
			if i == maxFrames {
				fmt.Fprintf(&b, "\n  … %d more", len(frames)-maxFrames)
				break
			}
			fmt.Fprintf(&b, "\n  at %s", f)
		}
	}
	return clip(b.String(), maxMessage)
}

// siteOf is a frame without its address-library id, which would split groups
// across logger versions.
func siteOf(f crash.Frame) string {
	f.Function = ""
	return f.String()
}

func customFields(r *crash.Report, a mods.Attribution) map[string]any {
	fields := map[string]any{
		"crash_exception": clip(r.Exception, 255),
		"crash_site":      clip(siteOf(r.Address), 255),
		"attribution":     string(a.Evidence),
		"crash_source":    clip(r.Source, 255),
		"game":            r.Game, // the edition: skyrimse, skyrimle, fallout4vr, oblivionremastered, ... (app.Games keys)
	}
	if r.GPU != "" {
		fields["gpu"] = clip(r.GPU, 255)
	}
	if len(a.Plugins) > 0 {
		fields["plugins_in_use"] = a.Plugins
	}
	return fields
}

func breadcrumbs(lines []crash.LogLine) []map[string]any {
	if len(lines) > maxBreadcrumbs {
		lines = lines[len(lines)-maxBreadcrumbs:]
	}
	var out []map[string]any
	for _, l := range lines {
		out = append(out, map[string]any{
			"type": "log", "level": l.Level, "category": l.Source,
			"message": clip(scrubPaths(l.Text), 500), "ago_ms": 0,
		})
	}
	return out
}

// scrubPaths removes the player's user name from Windows paths
// (C:\Users\<name>\..., /home/<name>/...).
func scrubPaths(s string) string {
	for _, prefix := range []string{`\Users\`, `/Users/`, `/home/`} {
		for start := 0; ; {
			i := strings.Index(strings.ToLower(s[start:]), strings.ToLower(prefix))
			if i < 0 {
				break
			}
			i += start + len(prefix)
			end := strings.IndexAny(s[i:], `\/`)
			if end < 0 {
				break
			}
			s = s[:i] + "<user>" + s[i+end:]
			start = i + len("<user>")
		}
	}
	return s
}

// stableUUID is a UUID derived from the crash, so sending the same crash
// twice is recognisable as the same event.
func stableUUID(parts ...string) string {
	sum := sha256.Sum256([]byte(strings.Join(parts, "\x00")))
	sum[6] = sum[6]&0x0f | 0x50 // version 5-style (name based)
	sum[8] = sum[8]&0x3f | 0x80
	h := hex.EncodeToString(sum[:16])
	return h[0:8] + "-" + h[8:12] + "-" + h[12:16] + "-" + h[16:20] + "-" + h[20:32]
}

func clip(s string, n int) string {
	if len(s) <= n {
		return s
	}
	cut := n
	for cut > 0 && (s[cut]&0xC0) == 0x80 {
		cut--
	}
	return s[:cut]
}
