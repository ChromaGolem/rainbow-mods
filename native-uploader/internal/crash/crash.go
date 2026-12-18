// Package crash reads what a crashed game left behind (a Crash Logger SSE or
// Buffout 4 log, a REDengine crash dump) into one shape the rest of the
// reporter works with. Nothing here sends anything.
package crash

import (
	"fmt"
	"strings"
	"time"
)

// Frame is one place in native code: a module and an offset into it.
type Frame struct {
	Module   string // "SkyrimSE.exe", "MyMod.dll"
	Offset   uint64 // offset from the module's base
	Function string // address library id and offset when the log has one ("68782+0xF2")
}

// String is "MyMod.dll+00123AB", the way the crash loggers print it.
func (f Frame) String() string {
	if f.Module == "" {
		return "an unknown module"
	}
	s := fmt.Sprintf("%s+%07X", f.Module, f.Offset)
	if f.Function != "" {
		s += " (" + f.Function + ")"
	}
	return s
}

// LoadedFile is a native plugin (an SKSE, F4SE or RED4ext DLL) or a data
// plugin (.esp/.esm/.esl) the game had loaded.
type LoadedFile struct {
	Name    string
	Version string
}

// LogLine is a line from a game or framework log written shortly before the
// crash (Papyrus, Cyber Engine Tweaks, redscript), kept as possible
// breadcrumbs for a mod it names.
type LogLine struct {
	Source string // "papyrus", "cet", "redscript", "red4ext"
	Level  string // "info", "warning", "error"
	Text   string
	Path   string // the file or folder the line points at, when it names one
}

// Report is one crash.
type Report struct {
	Game          string // a games.Key ("skyrimse", "fallout4", "cyberpunk2077", ...)
	GameVersion   string // "1.6.1170"
	Loader        string // "skse", "f4se", "red4ext"
	LoaderVersion string
	Source        string // where it came from: "CrashLoggerSSE 1.14.1", "Buffout 4 1.26.2", "REDengine crash dump"
	File          string // the crash file (never sent)
	Fingerprint   string // stable id of the crash file, to send it once
	Time          time.Time

	Exception string // "EXCEPTION_ACCESS_VIOLATION"
	Address   Frame  // where it crashed

	CallStack []Frame // most recent first; unwound by the crash logger when it could
	Stack     []Frame // return addresses found on the stack, most recent first (noisier)

	// Data plugins whose records were in use at the crash (registers, stack,
	// "POSSIBLE RELEVANT OBJECTS"), in the order they appear
	PluginRefs []string

	NativePlugins []LoadedFile // SKSE/F4SE/RED4ext DLLs
	DataPlugins   []LoadedFile // load order

	OS  string // "Microsoft Windows 11 Pro v10.0.22631"
	GPU string

	Log []LogLine // framework log lines from the crashed session
}

// Modules lists every module in the call stack and stack scan, in order, once.
func (r *Report) Modules() []string {
	seen := map[string]bool{}
	var out []string
	for _, frames := range [][]Frame{{r.Address}, r.CallStack, r.Stack} {
		for _, f := range frames {
			k := strings.ToLower(f.Module)
			if f.Module != "" && !seen[k] {
				seen[k] = true
				out = append(out, f.Module)
			}
		}
	}
	return out
}

// WindowsVersion is "10.0.22631" from the OS line, or "".
func (r *Report) WindowsVersion() string {
	i := strings.LastIndex(r.OS, " v")
	if i < 0 {
		return ""
	}
	return strings.TrimSpace(r.OS[i+2:])
}
