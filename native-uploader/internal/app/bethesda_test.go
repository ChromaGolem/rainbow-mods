package app

import (
	"context"
	"io"
	"net/http/httptest"
	"os"
	"path/filepath"
	"strings"
	"testing"
	"time"

	"github.com/ChromaGolem/rainbow-mods/native-uploader/internal/crash/crashtest"
	"github.com/ChromaGolem/rainbow-mods/native-uploader/internal/report"
)

// A PC with Starfield, Skyrim LE, New Vegas, Fallout 3, Oblivion and Oblivion
// Remastered in one Steam library.
func bethesdaPC(t *testing.T) (Platform, map[string]string) {
	root := t.TempDir()
	steam := filepath.Join(root, "Steam")
	common := filepath.Join(steam, "steamapps", "common")
	docs := filepath.Join(root, "Documents")
	local := filepath.Join(root, "AppData", "Local")
	dirs := map[string]string{}
	for _, g := range []struct{ key, id, folder, exe string }{
		{"starfield", "1716740", "Starfield", "Starfield.exe"},
		{"skyrimle", "72850", "Skyrim", "TESV.exe"},
		{"falloutnv", "22380", "Fallout New Vegas", "FalloutNV.exe"},
		{"fallout3", "22370", "Fallout 3 goty", "Fallout3.exe"},
		{"oblivion", "22330", "Oblivion", "Oblivion.exe"},
		{"oblivionremastered", "2623190", "Oblivion Remastered", "OblivionRemastered/Binaries/Win64/OblivionRemastered-Win64-Shipping.exe"},
	} {
		write(t, filepath.Join(steam, "steamapps", "appmanifest_"+g.id+".acf"), `"AppState" { "appid" "`+g.id+`" "installdir" "`+g.folder+`" }`)
		dirs[g.key] = filepath.Join(common, g.folder)
		write(t, filepath.Join(dirs[g.key], filepath.FromSlash(g.exe)), "")
	}
	os.MkdirAll(filepath.Join(docs, "My Games", "Starfield", "SFSE", "Crashlogs"), 0o755)
	os.MkdirAll(filepath.Join(docs, "My Games", "Skyrim"), 0o755)
	os.MkdirAll(filepath.Join(docs, "My Games", "Oblivion Remastered", "Saved", "Crashes"), 0o755)
	return Platform{Documents: docs, LocalAppData: local, SteamDir: steam}, dirs
}

func TestDiscoverBethesdaGames(t *testing.T) {
	p, dirs := bethesdaPC(t)
	got := map[string]Install{}
	for _, in := range Discover(p, Overrides{}) {
		got[in.Game.Key] = in
	}
	for key, dir := range dirs {
		if got[key].Dir != dir {
			t.Errorf("%s: dir %q, want %q", key, got[key].Dir, dir)
		}
	}
	paths := func(key string) []string {
		var out []string
		for _, d := range got[key].CrashDirs {
			out = append(out, d.Path)
		}
		return out
	}
	if sf := paths("starfield"); len(sf) != 1 || !strings.HasSuffix(sf[0], filepath.Join("Starfield", "SFSE", "Crashlogs")) {
		t.Errorf("starfield crash dirs %v", sf)
	}
	if !strings.HasSuffix(got["starfield"].PapyrusLog, filepath.Join("Starfield", "Logs", "Script", "Papyrus.0.log")) {
		t.Errorf("starfield papyrus %q", got["starfield"].PapyrusLog)
	}
	if nv := paths("falloutnv"); len(nv) != 2 || nv[0] != dirs["falloutnv"] || nv[1] != filepath.Join(dirs["falloutnv"], "Crash Logs") {
		t.Errorf("new vegas crash dirs %v", nv)
	}
	if got["falloutnv"].PapyrusLog != "" {
		t.Error("New Vegas has no Papyrus")
	}
	if fo3 := paths("fallout3"); len(fo3) != 3 || !strings.HasSuffix(fo3[2], filepath.Join("Data", "FOSE", "Plugins", "Crash Logs")) {
		t.Errorf("fallout 3 crash dirs %v", fo3)
	}
	if le := paths("skyrimle"); len(le) != 1 || le[0] != dirs["skyrimle"] {
		t.Errorf("skyrim le crash dirs %v", le)
	}
	or := got["oblivionremastered"]
	if len(or.CrashDirs) != 2 || !or.CrashDirs[0].Folders || or.RainbowDirs[0] != filepath.Join(dirs["oblivionremastered"], "OblivionRemastered", "Content", "Dev", "ObvData", "Data", "Rainbow") {
		t.Errorf("oblivion remastered %+v", or)
	}

	// The game plugin passes the running exe; the game folder is above it for Oblivion Remastered (and Cyberpunk)
	exe := filepath.Join(dirs["oblivionremastered"], "OblivionRemastered", "Binaries", "Win64", "OblivionRemastered-Win64-Shipping.exe")
	if g, dir, ok := GameForExe(exe); !ok || g.Key != "oblivionremastered" || dir != dirs["oblivionremastered"] {
		t.Errorf("oblivion remastered exe: %v %q", g.Key, dir)
	}
	if g, dir, ok := GameForExe(filepath.Join(dirs["falloutnv"], "FalloutNV.exe")); !ok || g.Key != "falloutnv" || dir != dirs["falloutnv"] {
		t.Errorf("new vegas exe: %v %q", g.Key, dir)
	}
	cp := filepath.Join(t.TempDir(), "Cyberpunk 2077")
	write(t, filepath.Join(cp, "bin", "x64", "Cyberpunk2077.exe"), "")
	if g, dir, ok := GameForExe(filepath.Join(cp, "bin", "x64", "Cyberpunk2077.exe")); !ok || g.Key != "cyberpunk2077" || dir != cp {
		t.Errorf("cyberpunk exe: %v %q", g.Key, dir)
	}
}

func TestScanBethesdaGames(t *testing.T) {
	p, dirs := bethesdaPC(t)
	c := &collector{}
	srv := httptest.NewServer(c)
	defer srv.Close()
	dir := t.TempDir()
	r := &Reporter{State: LoadState(dir), Dir: dir, Platform: p, Sender: report.NewSender(srv.URL), Asker: &scripted{noticeOK: true}, Out: io.Discard, Now: time.Now}
	r.State.Consent = ConsentAlways
	ctx := context.Background()
	reg := func(game, id, body string) {
		write(t, filepath.Join(dirs[game], "Data", "Rainbow", id+".json"), `{"rainbow":1,"id":"`+id+`","version":"1.0","key":"`+key+`",`+body+`}`)
	}
	reg("starfield", "better-ship-parts", `"dlls":["BetterShipParts.dll"]`)
	reg("falloutnv", "wasteland-fixes", `"plugins":["Wasteland Fixes.esp"]`)
	reg("skyrimle", "frostfall-classic", `"dlls":["FrostfallClassic.dll"]`)

	copyFile(t, "../../testdata/starfield/2026-12-18-20-15-03.log", filepath.Join(p.Documents, "My Games", "Starfield", "SFSE", "Crashlogs", "2026-12-18-20-15-03.log"))
	copyFile(t, "../../testdata/skyrimle/crash_2026_12_18_20_15_1.log", filepath.Join(dirs["skyrimle"], "crash_2026_12_18_20_15_1.log"))
	nvLog := filepath.Join(dirs["falloutnv"], "CrashLogger.log")
	copyFile(t, "../../testdata/falloutnv/CrashLogger.log", nvLog)
	if err := r.Scan(ctx); err != nil {
		t.Fatal(err)
	}
	hosts := map[string]string{}
	for _, e := range c.events {
		hosts[e["mod_id"].(string)] = e["host_game"].(string) + " " + e["loader"].(string)
	}
	want := map[string]string{"better-ship-parts": "starfield sfse", "wasteland-fixes": "fallout-new-vegas nvse", "frostfall-classic": "skyrim skse"}
	if len(c.events) != 3 || len(hosts) != 3 {
		t.Fatalf("events %d: %v", len(c.events), hosts)
	}
	for id, h := range want {
		if hosts[id] != h {
			t.Errorf("%s: %q, want %q", id, hosts[id], h)
		}
	}

	// Next launch: Crash Logger copies the log into "Crash Logs" and starts a clean CrashLogger.log.
	// Neither is a new crash.
	copyFile(t, "../../testdata/falloutnv/CrashLogger.log", filepath.Join(dirs["falloutnv"], "Crash Logs", "CrashLogger_2026-12-18_20-15-03.log"))
	write(t, nvLog, "Plucky Ghoul version 5.17 at 2026-12-18 21:00:00\nWhen asking for help, please send the whole log file!\n")
	old := time.Now().Add(-3 * time.Minute)
	os.Chtimes(nvLog, old, old)
	r.Scan(ctx)
	if len(c.events) != 3 {
		t.Fatalf("a copied log or a clean session was sent again: %d events", len(c.events))
	}

	// A later crash rewrites CrashLogger.log under the same name: that one is sent
	write(t, nvLog, strings.Replace(mustRead(t, "../../testdata/falloutnv/CrashLogger.log"), "20:15:03", "21:30:00", 1))
	os.Chtimes(nvLog, old.Add(time.Minute), old.Add(time.Minute))
	r.Scan(ctx)
	if len(c.events) != 4 || c.events[3]["mod_id"] != "wasteland-fixes" {
		t.Fatalf("second New Vegas crash: %d events", len(c.events))
	}
}

func TestScanOblivionRemastered(t *testing.T) {
	p, dirs := bethesdaPC(t)
	c := &collector{}
	srv := httptest.NewServer(c)
	defer srv.Close()
	dir := t.TempDir()
	r := &Reporter{State: LoadState(dir), Dir: dir, Platform: p, Sender: report.NewSender(srv.URL), Asker: &scripted{noticeOK: true}, Out: io.Discard, Now: time.Now}
	r.State.Consent = ConsentAlways
	write(t, filepath.Join(dirs["oblivionremastered"], "OblivionRemastered", "Content", "Dev", "ObvData", "Data", "Rainbow", "gate-fixes.json"),
		`{"rainbow":1,"id":"gate-fixes","version":"1.0","key":"`+key+`","dlls":["GateFixes.dll"]}`)
	folder := filepath.Join(p.Documents, "My Games", "Oblivion Remastered", "Saved", "Crashes", "UECC-Windows-0123456789ABCDEF_0000")
	dump := crashtest.Dump{
		Code: 0xC0000005, Address: 0x7FFA00011234,
		Modules: []crashtest.Module{
			{Path: `C:\Games\Oblivion Remastered\OblivionRemastered\Binaries\Win64\OblivionRemastered-Win64-Shipping.exe`, Base: 0x7FF600000000, Size: 0x8000000},
			{Path: `C:\Games\Oblivion Remastered\OblivionRemastered\Binaries\Win64\OBSE\Plugins\GateFixes.dll`, Base: 0x7FFA00000000, Size: 0x40000},
		},
	}
	write(t, filepath.Join(folder, "UEMinidump.dmp"), string(dump.Build()))
	old := time.Now().Add(-5 * time.Minute)
	os.Chtimes(folder, old, old)
	r.Scan(context.Background())
	if len(c.events) != 1 || c.events[0]["host_game"] != "oblivion" || c.events[0]["loader"] != "obse64" {
		t.Fatalf("events %v", c.events)
	}
	if f := c.events[0]["custom_fields"].(map[string]any); f["game"] != "oblivionremastered" {
		t.Errorf("edition %v", f["game"])
	}
}
