package mods_test

import (
	"os"
	"path/filepath"
	"strings"
	"testing"

	"github.com/ChromaGolem/rainbow-mods/native-uploader/internal/crash"
	"github.com/ChromaGolem/rainbow-mods/native-uploader/internal/mods"
)

const key = "rbm_0123456789abcdef0123456789abcdef"

func TestLoad(t *testing.T) {
	dir := t.TempDir()
	other := t.TempDir()
	write := func(d, name, body string) { os.WriteFile(filepath.Join(d, name), []byte(body), 0o644) }
	write(dir, "frostfall.json", `{"rainbow":1,"id":"frostfall-tweaks","name":"Frostfall Tweaks","version":"2.1.0","key":"`+key+`","dlls":["FrostfallTweaks.dll"]}`)
	write(dir, "broken.json", `{"rainbow":1,`)
	write(dir, "badkey.json", `{"rainbow":1,"id":"x","key":"rbw_secret","dlls":["x.dll"]}`)
	write(dir, "nofiles.json", `{"rainbow":1,"id":"y","key":"`+key+`"}`)
	write(dir, "abs.json", `{"rainbow":1,"id":"z","key":"`+key+`","paths":["../../Windows"]}`)
	write(dir, "notes.txt", `ignored`)
	write(other, "dupe.json", `{"rainbow":1,"id":"Frostfall-Tweaks","key":"`+key+`","dlls":["Other.dll"]}`)

	regs, problems := mods.Load([]string{dir, other, filepath.Join(dir, "missing")})
	if len(regs) != 1 || regs[0].ID != "frostfall-tweaks" || regs[0].DLLs[0] != "FrostfallTweaks.dll" {
		t.Fatalf("regs %+v", regs)
	}
	if len(problems) != 4 {
		t.Fatalf("problems %+v", problems)
	}
	all := ""
	for _, p := range problems {
		all += filepath.Base(p.File) + ": " + p.Err.Error() + "\n"
	}
	for _, want := range []string{"broken.json: not valid JSON", "badkey.json: \"key\" must be the mod key", "nofiles.json: list the mod's files", "abs.json: path \"../../Windows\" must be relative"} {
		if !strings.Contains(all, want) {
			t.Errorf("missing %q in\n%s", want, all)
		}
	}
}

func reg(id string, f func(*mods.Registration)) *mods.Registration {
	r := &mods.Registration{Format: 1, ID: id, Key: key, Version: "1.0"}
	f(r)
	return r
}

func TestAttribute(t *testing.T) {
	r := &crash.Report{
		Game:       "skyrimse",
		Exception:  "EXCEPTION_ACCESS_VIOLATION",
		Address:    crash.Frame{Module: "SkyrimSE.exe", Offset: 0x100},
		CallStack:  []crash.Frame{{Module: "SkyrimSE.exe", Offset: 0x100}, {Module: "Callstack.dll", Offset: 0x20}},
		Stack:      []crash.Frame{{Module: "OnStack.dll", Offset: 0x30}, {Module: "Callstack.dll", Offset: 0x40}},
		PluginRefs: []string{"Riverwood Expanded.esp"},
		Log: []crash.LogLine{
			{Source: "papyrus", Level: "error", Text: "error in RWE_Door", Path: "papyrus:RWE_DoorScript"},
			{Source: "papyrus", Level: "error", Text: "someone else", Path: "papyrus:Other"},
		},
	}
	regs := []*mods.Registration{
		reg("callstack", func(r *mods.Registration) { r.DLLs = []string{"callstack.DLL"} }),
		reg("onstack", func(r *mods.Registration) { r.DLLs = []string{"On*.dll"} }),
		reg("records", func(r *mods.Registration) {
			r.Plugins = []string{"Riverwood Expanded.esp"}
			r.Scripts = []string{"RWE_*"}
		}),
		reg("loaded-only", func(r *mods.Registration) { r.DLLs = []string{"Innocent.dll"}; r.Plugins = []string{"Innocent.esp"} }),
		reg("other-game", func(r *mods.Registration) { r.DLLs = []string{"Callstack.dll"}; r.Games = []string{"fallout4"} }),
	}
	got := mods.Attribute(r, regs)
	if len(got) != 3 {
		t.Fatalf("got %d attributions: %+v", len(got), got)
	}
	if got[0].Mod.ID != "callstack" || got[0].Evidence != mods.CallStack || len(got[0].Frames) != 2 {
		t.Errorf("callstack: %+v", got[0])
	}
	if got[1].Mod.ID != "onstack" || got[1].Evidence != mods.OnStack {
		t.Errorf("onstack: %+v", got[1])
	}
	if got[2].Mod.ID != "records" || got[2].Evidence != mods.Records || got[2].Plugins[0] != "Riverwood Expanded.esp" {
		t.Errorf("records: %+v", got[2])
	}
	if len(got[2].Log) != 1 || got[2].Log[0].Text != "error in RWE_Door" {
		t.Errorf("only the mod's own script errors become breadcrumbs: %+v", got[2].Log)
	}

	r.Address = crash.Frame{Module: "Callstack.dll", Offset: 0x20}
	if got := mods.Attribute(r, regs[:1]); got[0].Evidence != mods.CrashedIn {
		t.Errorf("crash inside the DLL: %+v", got[0])
	}

	// Nothing registered was involved: nothing to send
	r.CallStack, r.Stack, r.PluginRefs = nil, nil, nil
	r.Address = crash.Frame{Module: "SkyrimSE.exe"}
	if got := mods.Attribute(r, regs); len(got) != 0 {
		t.Errorf("expected no attribution, got %+v", got)
	}
}

func TestCyberpunkPaths(t *testing.T) {
	r := &crash.Report{
		Game:    "cyberpunk2077",
		Address: crash.Frame{Module: "NightCityTraffic.dll", Offset: 0x1234},
		Log: []crash.LogLine{
			{Source: "redscript", Level: "error", Path: "r6/scripts/NightCityTraffic/Spawner.reds"},
			{Source: "cet", Level: "info", Path: "bin/x64/plugins/cyber_engine_tweaks/mods/NightCityTraffic"},
			{Source: "redscript", Level: "warning", Path: "r6/scripts/NightCityTrafficAddon/x.reds"},
		},
	}
	got := mods.Attribute(r, []*mods.Registration{reg("nct", func(r *mods.Registration) {
		r.DLLs = []string{"NightCityTraffic.dll"}
		r.Paths = []string{"r6/scripts/NightCityTraffic/", `bin\x64\plugins\cyber_engine_tweaks\mods\NightCityTraffic`}
	})})
	if len(got) != 1 || got[0].Evidence != mods.CrashedIn || len(got[0].Log) != 2 {
		t.Fatalf("%+v", got)
	}
}
