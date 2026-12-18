package mods

import (
	"strings"

	"github.com/ChromaGolem/rainbow-mods/native-uploader/internal/crash"
)

// Evidence is how a crash was tied to a mod, strongest first.
type Evidence string

const (
	// The faulting instruction was in one of the mod's DLLs
	CrashedIn Evidence = "crashed_in"
	// One of the mod's DLLs was in the crash logger's unwound call stack
	CallStack Evidence = "call_stack"
	// A return address into one of the mod's DLLs was on the crashing thread's stack
	OnStack Evidence = "on_stack"
	// Records from one of the mod's plugins were in use at the crash
	Records Evidence = "records"
)

// Attribution is one registered mod a crash belongs to.
type Attribution struct {
	Mod      *Registration
	Evidence Evidence
	Frames   []crash.Frame // the mod's own frames, most recent first
	Plugins  []string      // the mod's plugins whose records were in use
	Log      []crash.LogLine
}

// Attribute finds the registered mods whose code or records were part of the
// crash. Mods that were merely loaded aren't included: with no registered mod
// involved, the result is empty and nothing is sent.
func Attribute(r *crash.Report, regs []*Registration) []Attribution {
	var out []Attribution
	for _, reg := range regs {
		if !reg.ForGame(r.Game) {
			continue
		}
		a := Attribution{Mod: reg}
		ownsDLL := func(f crash.Frame) bool {
			for _, pattern := range reg.DLLs {
				if f.Module != "" && match(pattern, f.Module) {
					return true
				}
			}
			return false
		}
		if ownsDLL(r.Address) {
			a.Evidence = CrashedIn
			a.Frames = append(a.Frames, r.Address)
		}
		for _, f := range r.CallStack {
			if ownsDLL(f) {
				if a.Evidence == "" {
					a.Evidence = CallStack
				}
				if !hasFrame(a.Frames, f) {
					a.Frames = append(a.Frames, f)
				}
			}
		}
		for _, f := range r.Stack {
			if ownsDLL(f) {
				if a.Evidence == "" {
					a.Evidence = OnStack
				}
				if !hasFrame(a.Frames, f) && len(a.Frames) < 16 {
					a.Frames = append(a.Frames, f)
				}
			}
		}
		for _, p := range r.PluginRefs {
			for _, pattern := range reg.Plugins {
				if match(pattern, p) {
					if a.Evidence == "" {
						a.Evidence = Records
					}
					a.Plugins = append(a.Plugins, p)
					break
				}
			}
		}
		if a.Evidence == "" {
			continue
		}
		a.Log = ownLogLines(r.Log, reg)
		out = append(out, a)
	}
	return out
}

func hasFrame(frames []crash.Frame, f crash.Frame) bool {
	for _, have := range frames {
		if strings.EqualFold(have.Module, f.Module) && have.Offset == f.Offset {
			return true
		}
	}
	return false
}

// ownLogLines keeps the log lines that point at the mod's files or scripts.
func ownLogLines(lines []crash.LogLine, reg *Registration) []crash.LogLine {
	var out []crash.LogLine
	for _, l := range lines {
		if mine(l, reg) {
			out = append(out, l)
		}
	}
	return out
}

func mine(l crash.LogLine, reg *Registration) bool {
	if scripts, ok := strings.CutPrefix(l.Path, "papyrus:"); ok {
		for _, s := range strings.Fields(scripts) {
			for _, pattern := range reg.Scripts {
				if match(pattern, s) {
					return true
				}
			}
		}
		return false
	}
	for _, pattern := range reg.Paths {
		if matchPath(pattern, l.Path) {
			return true
		}
	}
	return false
}
