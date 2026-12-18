package crash_test

import (
	"os"
	"path/filepath"
	"reflect"
	"strings"
	"testing"
	"time"

	"github.com/ChromaGolem/rainbow-mods/native-uploader/internal/crash"
	"github.com/ChromaGolem/rainbow-mods/native-uploader/internal/crash/crashtest"
)

func parse(t *testing.T, path string) *crash.Report {
	t.Helper()
	raw, err := os.ReadFile(path)
	if err != nil {
		t.Fatal(err)
	}
	r, err := crash.ParseCrashLog(path, raw)
	if err != nil {
		t.Fatal(err)
	}
	return r
}

func TestCrashLoggerSSE(t *testing.T) {
	r := parse(t, "../../testdata/skyrim/crash-2026-12-18-20-15-03.log")
	check := func(name string, got, want any) {
		t.Helper()
		if !reflect.DeepEqual(got, want) {
			t.Errorf("%s = %#v, want %#v", name, got, want)
		}
	}
	check("game", r.Game, "skyrimse")
	check("version", r.GameVersion, "1.6.1170")
	check("loader", r.Loader, "skse")
	check("source", r.Source, "CrashLoggerSSE 1.15.0")
	check("exception", r.Exception, "EXCEPTION_ACCESS_VIOLATION")
	check("address", r.Address.String(), "FrostfallTweaks.dll+0013C4D")
	check("time", r.Time, time.Date(2026, 12, 18, 20, 15, 3, 0, time.Local))
	check("call stack", len(r.CallStack), 6)
	check("frame 2", r.CallStack[2].String(), "SkyrimSE.exe+0CD8F74 (68617+0x34)")
	check("frame 5", r.CallStack[5].Module, "ntdll.dll")
	check("stack", len(r.Stack), 3)
	check("stack 2", r.Stack[2].String(), "po3_Tweaks.dll+0000100")
	// File: lines, and the winning plugin of each "Modified by" chain
	check("plugin refs", r.PluginRefs, []string{"Skyrim.esm", "Hearthfire Warmth.esp", "Riverwood Expanded.esp"})
	check("native plugins", r.NativePlugins, []crash.LoadedFile{{"FrostfallTweaks.dll", "2.1.0"}, {"po3_Tweaks.dll", "1.9"}, {"SSEEngineFixes.dll", ""}})
	check("load order", len(r.DataPlugins), 6)
	check("light plugin", r.DataPlugins[5].Name, "Lantern Tweaks.esl")
	check("os", r.WindowsVersion(), "10.0.22631")
	check("gpu", r.GPU, "Nvidia GA104 [GeForce RTX 3070]")
	check("modules", r.Modules(), []string{"FrostfallTweaks.dll", "SkyrimSE.exe", "KERNEL32.DLL", "ntdll.dll", "po3_Tweaks.dll"})
	if len(r.Fingerprint) != 16 {
		t.Errorf("fingerprint %q", r.Fingerprint)
	}
}

func TestBuffout4(t *testing.T) {
	r := parse(t, "../../testdata/fallout4/crash-2026-12-17-09-41-22.log")
	if r.Game != "fallout4" || r.Loader != "f4se" || r.GameVersion != "1.10.984" || r.Source != "Buffout 4 1.31.1" {
		t.Errorf("header: %+v", r)
	}
	if r.Address.String() != "Fallout4.exe+27BBA80 (1016072+0x20)" {
		t.Errorf("address %s", r.Address)
	}
	if !reflect.DeepEqual(r.PluginRefs, []string{"Sanctuary Overhaul.esp"}) {
		t.Errorf("refs %v", r.PluginRefs)
	}
	if len(r.NativePlugins) != 2 || r.NativePlugins[1] != (crash.LoadedFile{Name: "SanctuaryScripts.dll", Version: "0.4"}) {
		t.Errorf("f4se plugins %v", r.NativePlugins)
	}
	if len(r.DataPlugins) != 3 {
		t.Errorf("plugins %v", r.DataPlugins)
	}
}

func TestOtherVariants(t *testing.T) {
	vr := "Skyrim VR v1.4.15\nCrashLoggerVR v1-14-0-0\n\nUnhandled exception \"EXCEPTION_ACCESS_VIOLATION\" at 0x7FF5EDB10000\n\nPROBABLE CALL STACK:\n\t[0] 0x7FF6203AC913 SkyrimVR.exe+05FC913\n"
	r, err := crash.ParseCrashLog("crash-x.log", []byte(vr))
	if err != nil {
		t.Fatal(err)
	}
	if r.Game != "skyrimvr" || r.Address.Module != "SkyrimVR.exe" {
		t.Errorf("an address without a module falls back to the top frame: %+v", r.Address)
	}

	noStack := "Fallout 4 VR v1.2.72\nBuffout 4 v1.26.2\n\nUnhandled exception \"EXCEPTION_ACCESS_VIOLATION\" at 0x7FF5EDB10000\n"
	r, err = crash.ParseCrashLog("crash-y.log", []byte(noStack))
	if err != nil || r.Game != "fallout4vr" || r.Address.String() != "an unknown module" {
		t.Errorf("%+v %v", r, err)
	}

	for _, bad := range []string{"", "hello\nworld", "Skyrim SSE v1.6.1170\nCrashLoggerSSE v1-14-1-0\n\nno exception here\n"} {
		if _, err := crash.ParseCrashLog("x.log", []byte(bad)); err != crash.ErrNotACrashLog {
			t.Errorf("%q: got %v", bad, err)
		}
	}
}

func cyberpunkDump() []byte {
	return crashtest.Dump{
		Code:    0xC0000005,
		Address: 0x7FFA00011234,
		Modules: []crashtest.Module{
			{Path: `C:\Games\Cyberpunk 2077\bin\x64\Cyberpunk2077.exe`, Base: 0x7FF600000000, Size: 0x8000000, Version: [4]uint16{3, 0, 79, 11220}},
			{Path: `C:\Games\Cyberpunk 2077\red4ext\RED4ext.dll`, Base: 0x7FF900000000, Size: 0x100000, Version: [4]uint16{1, 27, 0, 0}},
			{Path: `C:\Games\Cyberpunk 2077\red4ext\plugins\NightCityTraffic\NightCityTraffic.dll`, Base: 0x7FFA00000000, Size: 0x40000, Version: [4]uint16{0, 9, 2, 0}},
			{Path: `C:\Windows\System32\ntdll.dll`, Base: 0x7FFD00000000, Size: 0x200000},
		},
		Stack: []uint64{0x1234, 0x7FFA00002000, 0xDEADBEEF, 0x7FF600123456, 0x7FFD00001000},
	}.Build()
}

func TestMinidump(t *testing.T) {
	d, err := crash.ParseMinidump(cyberpunkDump())
	if err != nil {
		t.Fatal(err)
	}
	if crash.ExceptionName(d.ExceptionCode) != "EXCEPTION_ACCESS_VIOLATION" {
		t.Errorf("code %x", d.ExceptionCode)
	}
	f, ok := d.Locate(d.ExceptionAddress)
	if !ok || f.String() != "NightCityTraffic.dll+0011234" {
		t.Errorf("crash site %v", f)
	}
	if len(d.Modules) != 4 || d.Modules[0].Name() != "Cyberpunk2077.exe" || d.Modules[0].Version != "3.0.79.11220" {
		t.Errorf("modules %+v", d.Modules)
	}
	var got []string
	for _, f := range d.Stack {
		got = append(got, f.String())
	}
	want := []string{"NightCityTraffic.dll+0002000", "Cyberpunk2077.exe+0123456", "ntdll.dll+0001000"}
	if !reflect.DeepEqual(got, want) {
		t.Errorf("stack %v, want %v", got, want)
	}

	if _, err := crash.ParseMinidump([]byte("MDMP short")); err == nil {
		t.Error("a truncated dump should fail")
	}
	if _, err := crash.ParseMinidump(make([]byte, 64)); err == nil {
		t.Error("not a dump")
	}
}

func TestREDReportAndLogs(t *testing.T) {
	queue := t.TempDir()
	folder := filepath.Join(queue, "Cyberpunk2077-20261218-201503-1234-5678")
	os.MkdirAll(folder, 0o755)
	os.WriteFile(filepath.Join(folder, "Cyberpunk2077.dmp"), cyberpunkDump(), 0o644)
	os.WriteFile(filepath.Join(folder, "stacktrace.txt"), []byte("Error reason: Unhandled exception\nExpression: EXCEPTION_ACCESS_VIOLATION (0xC0000005)\nMessage: The thread attempted to read inaccessible data at 0x0.\n"), 0o644)

	if !crash.IsREDReportFolder(filepath.Base(folder)) || crash.IsREDReportFolder("Witcher3-2026") {
		t.Error("folder name check")
	}
	r, err := crash.ParseREDReport(folder)
	if err != nil {
		t.Fatal(err)
	}
	if r.Game != "cyberpunk2077" || r.GameVersion != "3.0.79.11220" || r.Loader != "red4ext" || r.LoaderVersion != "1.27.0.0" {
		t.Errorf("header %+v", r)
	}
	if r.Exception != "EXCEPTION_ACCESS_VIOLATION" || r.Address.String() != "NightCityTraffic.dll+0011234" {
		t.Errorf("crash %s at %s", r.Exception, r.Address)
	}
	if r.Time != time.Date(2026, 12, 18, 20, 15, 3, 0, time.Local) {
		t.Errorf("time %v", r.Time)
	}
	if len(r.NativePlugins) != 1 || r.NativePlugins[0] != (crash.LoadedFile{Name: "NightCityTraffic.dll", Version: "0.9.2.0"}) {
		t.Errorf("plugins %v", r.NativePlugins)
	}

	game := t.TempDir()
	write := func(rel, text string, mod time.Time) {
		p := filepath.Join(game, filepath.FromSlash(rel))
		os.MkdirAll(filepath.Dir(p), 0o755)
		os.WriteFile(p, []byte(text), 0o644)
		os.Chtimes(p, mod, mod)
	}
	during := r.Time.Add(-5 * time.Minute)
	write("r6/logs/redscript_rCURRENT.log", "[INFO] Compiling\n[ERROR - Fri, 18 Dec 2026 20:10:00] At C:\\Games\\Cyberpunk 2077\\r6\\scripts\\NightCityTraffic\\Spawner.reds:12:5:\n  method Foo not found\n[WARN] r6/scripts/OtherMod/x.reds:1: unused\n", during)
	write("bin/x64/plugins/cyber_engine_tweaks/mods/NightCityTraffic/NightCityTraffic.log", "[20:14:59] spawning 40 cars\n", during)
	write("bin/x64/plugins/cyber_engine_tweaks/scripting.log", "[error] old session\n", r.Time.Add(-48*time.Hour))
	r.ReadCyberpunkLogs(game)

	var paths []string
	for _, l := range r.Log {
		paths = append(paths, l.Source+" "+l.Level+" "+l.Path)
	}
	want := []string{
		"cet info bin/x64/plugins/cyber_engine_tweaks/mods/NightCityTraffic",
		"redscript error r6/scripts/NightCityTraffic/Spawner.reds",
		"redscript warning r6/scripts/OtherMod/x.reds",
	}
	if !reflect.DeepEqual(paths, want) {
		t.Errorf("log lines\n%s\nwant\n%s", strings.Join(paths, "\n"), strings.Join(want, "\n"))
	}
}

func TestPapyrusLog(t *testing.T) {
	r := parse(t, "../../testdata/skyrim/crash-2026-12-18-20-15-03.log")
	log := filepath.Join(t.TempDir(), "Papyrus.0.log")
	os.WriteFile(log, []byte(`[12/18/2026 - 08:14:50PM] Papyrus log opened (PC)
[12/18/2026 - 08:14:58PM] error: Cannot call GetActorValue() on a None object, aborting function call
stack:
	[alias Follower on quest FFT_Main (2A012345)].FFT_FollowerScript.OnUpdate() - "FFT_FollowerScript.psc" Line 88
	[alias Follower on quest FFT_Main (2A012345)].FFT_BaseScript.Tick() - "FFT_BaseScript.psc" Line 12
[12/18/2026 - 08:14:59PM] warning: Assigning None to a non-object variable named "::temp3"
stack:
	[Active effect 1 on  (00000014)].magicSlowTimeScript.OnEffectStart() - "magicSlowTimeScript.psc" Line ?
[12/18/2026 - 08:15:00PM] VM is freezing...
`), 0o644)
	os.Chtimes(log, r.Time, r.Time)
	r.ReadPapyrusLog(log)
	if len(r.Log) != 2 {
		t.Fatalf("%+v", r.Log)
	}
	if r.Log[0].Path != "papyrus:FFT_FollowerScript FFT_BaseScript" || r.Log[0].Level != "error" {
		t.Errorf("%+v", r.Log[0])
	}
	if r.Log[1].Path != "papyrus:magicSlowTimeScript" || r.Log[1].Level != "warning" {
		t.Errorf("%+v", r.Log[1])
	}
}
