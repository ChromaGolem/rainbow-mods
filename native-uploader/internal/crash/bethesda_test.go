package crash_test

import (
	"os"
	"path/filepath"
	"reflect"
	"testing"
	"time"

	"github.com/ChromaGolem/rainbow-mods/native-uploader/internal/crash"
	"github.com/ChromaGolem/rainbow-mods/native-uploader/internal/crash/crashtest"
)

// The sample logs in testdata are laid out from each crash logger's source
// code (Trainwreck's shared format, Yvile's Crash Logger 5.17, kGnome's Crash
// Log), not copied from players' crashes.

func check(t *testing.T, name string, got, want any) {
	t.Helper()
	if !reflect.DeepEqual(got, want) {
		t.Errorf("%s = %#v, want %#v", name, got, want)
	}
}

func TestTrainwreckStarfield(t *testing.T) {
	r, err := crash.Parse(crash.FormatCrashLogger, "starfield", "../../testdata/starfield/2026-12-18-20-15-03.log")
	if err != nil {
		t.Fatal(err)
	}
	check(t, "game", r.Game, "starfield")
	check(t, "loader", r.Loader, "sfse")
	check(t, "version", r.GameVersion, "1.15.222")
	check(t, "source", r.Source, "trainwreck 1.4.0")
	check(t, "address", r.Address.String(), "BetterShipParts.dll+0011A20")
	check(t, "time", r.Time, time.Date(2026, 12, 18, 20, 15, 3, 0, time.Local))
	check(t, "call stack", len(r.CallStack), 5)
	check(t, "stack", len(r.Stack), 2)
	check(t, "native plugins", r.NativePlugins, []crash.LoadedFile{{"trainwreck.dll", "1.4.0"}, {"StarfieldEngineFixes.dll", "14.3"}, {"BetterShipParts.dll", "0.6.1"}})
	check(t, "gpu", r.GPU, "AMD Navi 22 [Radeon RX 6700 XT]")
}

func TestCrashLogger120MergedCallStack(t *testing.T) {
	log := "Skyrim SSE v1.6.1170\nCrashLoggerSSE v1-20-0-0\n\nUnhandled exception \"EXCEPTION_ACCESS_VIOLATION\" at 0x7FF620A88F74 SkyrimSE.exe+0CD8F74\n\n" +
		"CALL STACK ([P]robable / [S]tack scan):\n" +
		"\t[ 0][P] 0x7FF620A88F74      SkyrimSE.exe+0CD8F74 -> 68617+0x34\n" +
		"\t[ 1][P] 0x7FFB1A2B1000      FrostfallTweaks.dll+0011000\n" +
		"\t[ 2][S] 0x7FFB2C000100      po3_Tweaks.dll+0000100\n\nREGISTERS:\n\tRAX 0x0 (size_t) [0]\n"
	r, err := crash.ParseCrashLog("crash-2026-12-18-20-15-03.log", []byte(log))
	if err != nil {
		t.Fatal(err)
	}
	check(t, "call stack", len(r.CallStack), 2)
	check(t, "frame 1", r.CallStack[1].String(), "FrostfallTweaks.dll+0011000")
	check(t, "scanned", len(r.Stack), 1)
	check(t, "scanned 0", r.Stack[0].String(), "po3_Tweaks.dll+0000100")
}

func TestCobbCrashLoggerNewVegas(t *testing.T) {
	r, err := crash.Parse(crash.FormatCobb, "falloutnv", "../../testdata/falloutnv/CrashLogger.log")
	if err != nil {
		t.Fatal(err)
	}
	check(t, "game", r.Game, "falloutnv")
	check(t, "loader", r.Loader, "nvse")
	check(t, "version", r.GameVersion, "1.4.0.525")
	check(t, "loader version", r.LoaderVersion, "6.4.4.0")
	check(t, "source", r.Source, "Crash Logger 5.17")
	check(t, "time", r.Time, time.Date(2026, 12, 18, 20, 15, 3, 0, time.Local))
	check(t, "exception", r.Exception, "EXCEPTION_ACCESS_VIOLATION")
	// Calltrace offsets are rebased to 0x10000000 (DLLs) and 0x400000 (the exe); names get their extension back
	check(t, "address", r.Address.String(), "WastelandFixes.dll+0012A40 (WastelandFixes::OnFrame+0x20)")
	var calls []string
	for _, f := range r.CallStack {
		calls = append(calls, f.Module+"+"+hex(f.Offset))
	}
	check(t, "call stack", calls, []string{"WastelandFixes.dll+12A40", "FalloutNV.exe+46E6F5", "FalloutNV.exe+46B3E8", "KERNEL32.dll+17F33"})
	// Register and stack values inside a module are return-address candidates
	var stack []string
	for _, f := range r.Stack {
		stack = append(stack, f.String())
	}
	check(t, "stack", stack, []string{"WastelandFixes.dll+0000400", "WastelandFixes.dll+0012A40", "WastelandFixes.dll+0013000", "FalloutNV.exe+046E6F5"})
	check(t, "native plugins", r.NativePlugins, []crash.LoadedFile{{"WastelandFixes.dll", "1.3.0.0"}, {"jip_nvse.dll", "57.5.0.0"}})
	check(t, "load order", len(r.DataPlugins), 4)
	check(t, "light plugin", r.DataPlugins[3].Name, "Lantern Light.esl")
	check(t, "plugin refs", r.PluginRefs, []string{"Wasteland Fixes.esp", "FalloutNV.esm"})
}

func TestCobbCrashLoggerFallout3AndOblivion(t *testing.T) {
	for _, c := range []struct{ game, loader, file, dll, exe string }{
		{"fallout3", "fose", "../../testdata/fallout3/CrashLogger.log", "WastelandFixes.dll", "Fallout3.exe"},
		{"oblivion", "obse", "../../testdata/oblivion/CrashLogger.log", "CyrodiilFixes.dll", "Oblivion.exe"},
	} {
		r, err := crash.Parse(crash.FormatCobb, c.game, c.file)
		if err != nil {
			t.Fatal(c.game, err)
		}
		if r.Game != c.game || r.Loader != c.loader || r.Address.Module != c.dll || r.CallStack[1].Module != c.exe || r.LoaderVersion == "" {
			t.Errorf("%s: %+v", c.game, r)
		}
	}
}

func TestCobbSessionWithoutCrash(t *testing.T) {
	log := "Plucky Ghoul version 5.17 at 2026-12-18 20:15:03\nIf this file is empty, then your game didn't crash or something went so wrong even crash logger was useless! :snig:\n\nWhen asking for help, please send the whole log file!\n"
	if _, err := crash.ParseCobbLog("CrashLogger.log", []byte(log), "falloutnv"); err != crash.ErrNotACrashLog {
		t.Errorf("a clean session's log: %v", err)
	}
}

func TestSkyrimLECrashLog(t *testing.T) {
	r, err := crash.Parse(crash.FormatSkyrimLE, "skyrimle", "../../testdata/skyrimle/crash_2026_12_18_20_15_1.log")
	if err != nil {
		t.Fatal(err)
	}
	check(t, "game", r.Game, "skyrimle")
	check(t, "loader version", r.LoaderVersion, "1.9.32")
	check(t, "exception", r.Exception, "EXCEPTION_ACCESS_VIOLATION")
	check(t, "address", r.Address.String(), "FrostfallClassic.dll+0004A10")
	check(t, "call stack", len(r.CallStack), 2)
	check(t, "time", r.Time, time.Date(2026, 12, 18, 20, 15, 0, 0, time.Local))
	var stack []string
	for _, f := range r.Stack {
		stack = append(stack, f.String())
	}
	check(t, "stack", stack, []string{"TESV.exe+0F0A1C4", "TESV.exe+089B672", "FrostfallClassic.dll+0005000", "TESV.exe+0442210"})
	check(t, "native plugins", r.NativePlugins, []crash.LoadedFile{{"FrostfallClassic.dll", ""}, {"crash_log.dll", ""}})
	if _, err := crash.ParseSkyrimLELog("crash_x.log", []byte("Crash Log, version 4\n")); err != crash.ErrNotACrashLog {
		t.Errorf("no code: %v", err)
	}
}

func TestUnrealOblivionRemastered(t *testing.T) {
	folder := filepath.Join(t.TempDir(), "UECC-Windows-0123456789ABCDEF_0000")
	os.MkdirAll(folder, 0o755)
	dump := crashtest.Dump{
		Code:    0xC0000005,
		Address: 0x7FFA00011234,
		Modules: []crashtest.Module{
			{Path: `C:\Games\Oblivion Remastered\OblivionRemastered\Binaries\Win64\OblivionRemastered-Win64-Shipping.exe`, Base: 0x7FF600000000, Size: 0x8000000, Version: [4]uint16{1, 511, 102, 0}},
			{Path: `C:\Games\Oblivion Remastered\OblivionRemastered\Binaries\Win64\obse64_0_411_140.dll`, Base: 0x7FF900000000, Size: 0x100000, Version: [4]uint16{0, 3, 2, 0}},
			{Path: `C:\Games\Oblivion Remastered\OblivionRemastered\Binaries\Win64\OBSE\Plugins\GateFixes.dll`, Base: 0x7FFA00000000, Size: 0x40000, Version: [4]uint16{1, 0, 0, 0}},
		},
		Stack: []uint64{0x7FFA00002000, 0x7FF600123456},
	}
	os.WriteFile(filepath.Join(folder, "UEMinidump.dmp"), dump.Build(), 0o644)
	os.WriteFile(filepath.Join(folder, "CrashContext.runtime-xml"), []byte("<FGenericCrashContext><RuntimeProperties><ErrorMessage>Unhandled Exception: EXCEPTION_ACCESS_VIOLATION reading address 0x0</ErrorMessage></RuntimeProperties></FGenericCrashContext>"), 0o644)

	r, err := crash.Parse(crash.FormatUnrealDump, "oblivionremastered", folder)
	if err != nil {
		t.Fatal(err)
	}
	check(t, "game", r.Game, "oblivionremastered")
	check(t, "loader", r.Loader, "obse64")
	check(t, "version", r.GameVersion, "1.511.102.0")
	check(t, "loader version", r.LoaderVersion, "0.3.2.0")
	check(t, "exception", r.Exception, "EXCEPTION_ACCESS_VIOLATION")
	check(t, "address", r.Address.String(), "GateFixes.dll+0011234")
	check(t, "native plugins", r.NativePlugins, []crash.LoadedFile{{"GateFixes.dll", "1.0.0.0"}})

	// Another Unreal game's crash folder isn't Oblivion's
	other := crashtest.Dump{Code: 0xC0000005, Address: 0x7FF600000010, Modules: []crashtest.Module{{Path: `C:\Games\Other\Other-Win64-Shipping.exe`, Base: 0x7FF600000000, Size: 0x1000}}}
	os.WriteFile(filepath.Join(folder, "UEMinidump.dmp"), other.Build(), 0o644)
	if _, err := crash.Parse(crash.FormatUnrealDump, "oblivionremastered", folder); err != crash.ErrNotACrashLog {
		t.Errorf("other game: %v", err)
	}
}

func hex(n uint64) string {
	const digits = "0123456789ABCDEF"
	if n == 0 {
		return "0"
	}
	var b []byte
	for ; n > 0; n /= 16 {
		b = append([]byte{digits[n%16]}, b...)
	}
	return string(b)
}
