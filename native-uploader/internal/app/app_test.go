package app

import (
	"bytes"
	"compress/gzip"
	"context"
	"encoding/json"
	"io"
	"net/http"
	"net/http/httptest"
	"os"
	"path/filepath"
	"strings"
	"sync"
	"testing"
	"time"

	"github.com/ChromaGolem/rainbow-mods/native-uploader/internal/crash/crashtest"
	"github.com/ChromaGolem/rainbow-mods/native-uploader/internal/report"
)

const key = "rbm_0123456789abcdef0123456789abcdef"

func write(t *testing.T, path, body string) {
	t.Helper()
	os.MkdirAll(filepath.Dir(path), 0o755)
	if err := os.WriteFile(path, []byte(body), 0o644); err != nil {
		t.Fatal(err)
	}
}

func copyFile(t *testing.T, from, to string) {
	raw, err := os.ReadFile(from)
	if err != nil {
		t.Fatal(err)
	}
	write(t, to, string(raw))
	old := time.Now().Add(-10 * time.Minute)
	os.Chtimes(to, old, old)
}

// A PC with Skyrim SE on a second Steam library, Fallout 4 found through
// the registry, Cyberpunk through a Mod Organizer 2 instance.
func fakePC(t *testing.T) (Platform, string, string, string) {
	root := t.TempDir()
	steam := filepath.Join(root, "Steam")
	lib := filepath.Join(root, "SteamLibrary")
	skyrim := filepath.Join(lib, "steamapps", "common", "Skyrim Special Edition")
	fallout := filepath.Join(root, "Bethesda", "Fallout 4")
	cyberpunk := filepath.Join(root, "GOG", "Cyberpunk 2077")
	local := filepath.Join(root, "AppData", "Local")
	docs := filepath.Join(root, "Documents")

	write(t, filepath.Join(steam, "steamapps", "libraryfolders.vdf"), `"libraryfolders"
{
	"0"	{ "path"	"`+strings.ReplaceAll(steam, `\`, `\\`)+`" }
	"1"	{ "path"	"`+strings.ReplaceAll(lib, `\`, `\\`)+`" }
}`)
	write(t, filepath.Join(lib, "steamapps", "appmanifest_489830.acf"), `"AppState" { "appid" "489830" "installdir" "Skyrim Special Edition" }`)
	write(t, filepath.Join(skyrim, "SkyrimSE.exe"), "")
	write(t, filepath.Join(fallout, "Fallout4.exe"), "")
	write(t, filepath.Join(cyberpunk, "bin", "x64", "Cyberpunk2077.exe"), "")
	os.MkdirAll(filepath.Join(docs, "My Games", "Skyrim Special Edition", "SKSE"), 0o755)
	os.MkdirAll(filepath.Join(docs, "My Games", "Fallout4", "F4SE"), 0o755)
	os.MkdirAll(filepath.Join(local, "REDEngine", "ReportQueue"), 0o755)

	mo2 := filepath.Join(local, "ModOrganizer", "Cyberpunk 2077")
	write(t, filepath.Join(mo2, "ModOrganizer.ini"), "[General]\ngameName=Cyberpunk 2077\ngamePath=@ByteArray("+strings.ReplaceAll(cyberpunk, `\`, `\\`)+")\n")

	p := Platform{
		Documents: docs, LocalAppData: local, SteamDir: steam,
		Registry: func(k, v string) string {
			if strings.HasSuffix(k, `Bethesda Softworks\Fallout4`) && v == "Installed Path" {
				return fallout
			}
			return ""
		},
	}
	return p, skyrim, fallout, mo2
}

func TestDiscover(t *testing.T) {
	p, skyrim, fallout, mo2 := fakePC(t)
	installs := Discover(p, Overrides{})
	got := map[string]Install{}
	for _, in := range installs {
		got[in.Game.Key] = in
	}
	if len(installs) != 3 {
		t.Fatalf("found %d: %+v", len(installs), installs)
	}
	if got["skyrimse"].Dir != skyrim || got["skyrimse"].RainbowDirs[0] != filepath.Join(skyrim, "Data", "Rainbow") {
		t.Errorf("skyrim %+v", got["skyrimse"])
	}
	if !strings.HasSuffix(got["skyrimse"].PapyrusLog, filepath.Join("Skyrim Special Edition", "Logs", "Script", "Papyrus.0.log")) {
		t.Errorf("papyrus %s", got["skyrimse"].PapyrusLog)
	}
	if got["fallout4"].Dir != fallout || !strings.HasSuffix(got["fallout4"].CrashDirs[0].Path, filepath.Join("Fallout4", "F4SE")) {
		t.Errorf("fallout %+v", got["fallout4"])
	}
	cp := got["cyberpunk2077"]
	if !strings.HasSuffix(cp.Dir, "Cyberpunk 2077") || !strings.HasSuffix(cp.CrashDirs[0].Path, filepath.Join("REDEngine", "ReportQueue")) {
		t.Errorf("cyberpunk %+v", cp)
	}

	// An MO2 mod's registration is found in the instance's mods folder
	os.MkdirAll(filepath.Join(mo2, "mods", "Night City Traffic", "Rainbow"), 0o755)
	cp = Discover(p, Overrides{})[2]
	if len(cp.RainbowDirs) != 2 || !strings.HasSuffix(cp.RainbowDirs[1], filepath.Join("mods", "Night City Traffic", "Rainbow")) {
		t.Errorf("mo2 dirs %v", cp.RainbowDirs)
	}

	// Overrides win
	other := t.TempDir()
	for _, in := range Discover(p, Overrides{GameDirs: map[string]string{"skyrimse": other}}) {
		if in.Game.Key == "skyrimse" && in.Dir != other {
			t.Errorf("override ignored: %s", in.Dir)
		}
	}

	if g, dir, ok := GameForExe(filepath.Join(skyrim, "skse64_loader.exe")); !ok || g.Key != "skyrimse" || dir != skyrim {
		t.Errorf("exe lookup %v %s", g.Key, dir)
	}
}

type collector struct {
	mu     sync.Mutex
	status int
	events []map[string]any
	keys   []string
}

func (c *collector) ServeHTTP(w http.ResponseWriter, r *http.Request) {
	c.mu.Lock()
	defer c.mu.Unlock()
	if c.status != 200 && c.status != 0 {
		w.WriteHeader(c.status)
		return
	}
	zr, _ := gzip.NewReader(r.Body)
	raw, _ := io.ReadAll(zr)
	var batch []map[string]any
	json.Unmarshal(raw, &batch)
	c.events = append(c.events, batch...)
	c.keys = append(c.keys, strings.Split(r.URL.Path, "/")[2])
	io.WriteString(w, "{}")
}

type scripted struct {
	answers  []Answer
	asked    []string
	notices  []string
	noticeOK bool
}

func (s *scripted) Notice(text, preview string) bool {
	s.notices = append(s.notices, text)
	return s.noticeOK
}

func (s *scripted) Ask(summary, preview string) Answer {
	s.asked = append(s.asked, summary)
	if _, err := os.Stat(preview); err != nil {
		panic("no preview written")
	}
	a := s.answers[0]
	s.answers = s.answers[1:]
	return a
}

func TestScan(t *testing.T) {
	p, skyrim, fallout, _ := fakePC(t)
	crashes := filepath.Join(p.Documents, "My Games", "Skyrim Special Edition", "SKSE")
	write(t, filepath.Join(skyrim, "Data", "Rainbow", "frostfall.json"),
		`{"rainbow":1,"id":"frostfall-tweaks","name":"Frostfall Tweaks","version":"2.1.0","key":"`+key+`","dlls":["FrostfallTweaks.dll"]}`)
	write(t, filepath.Join(fallout, "Data", "Rainbow", "sanctuary.json"),
		`{"rainbow":1,"id":"sanctuary-overhaul","version":"0.4","key":"rbm_ffffffffffffffffffffffffffffffff","plugins":["Sanctuary Overhaul.esp"]}`)

	c := &collector{}
	srv := httptest.NewServer(c)
	defer srv.Close()
	dir := t.TempDir()
	asker := &scripted{}
	var out bytes.Buffer
	r := &Reporter{State: LoadState(dir), Dir: dir, Platform: p, Sender: report.NewSender(srv.URL), Asker: asker, Out: &out, Now: time.Now}
	r.State.Consent = ConsentAsk
	ctx := context.Background()

	// 1. The player says no: nothing leaves, and they aren't asked again
	copyFile(t, "../../testdata/skyrim/crash-2026-12-18-20-15-03.log", filepath.Join(crashes, "crash-2026-12-18-20-15-03.log"))
	asker.answers = []Answer{No}
	if err := r.Scan(ctx); err != nil {
		t.Fatal(err)
	}
	if len(c.events) != 0 || len(asker.asked) != 1 {
		t.Fatalf("sent %d, asked %d", len(c.events), len(asker.asked))
	}
	if !strings.Contains(asker.asked[0], "Frostfall Tweaks was involved") || !strings.Contains(asker.asked[0], "the crash happened inside FrostfallTweaks.dll") {
		t.Errorf("summary:\n%s", asker.asked[0])
	}
	r.Scan(ctx)
	if len(asker.asked) != 1 {
		t.Error("asked twice about one crash")
	}

	// 2. A crash that involves no registered mod: not asked, not sent
	write(t, filepath.Join(crashes, "crash-2026-12-18-21-00-00.log"), strings.Replace(mustRead(t, "../../testdata/skyrim/crash-2026-12-18-20-15-03.log"), "FrostfallTweaks.dll", "SomeoneElse.dll", -1))
	old := time.Now().Add(-5 * time.Minute)
	os.Chtimes(filepath.Join(crashes, "crash-2026-12-18-21-00-00.log"), old, old)
	r.Scan(ctx)
	if len(asker.asked) != 1 || len(c.events) != 0 || !strings.Contains(out.String(), "no mod using Rainbow was involved") {
		t.Errorf("unregistered crash: asked %d, sent %d\n%s", len(asker.asked), len(c.events), out.String())
	}

	// 3. Fallout 4, player says always: sent now, and from then on without asking
	fo4 := filepath.Join(p.Documents, "My Games", "Fallout4", "F4SE")
	copyFile(t, "../../testdata/fallout4/crash-2026-12-17-09-41-22.log", filepath.Join(fo4, "crash-2026-12-17-09-41-22.log"))
	asker.answers = []Answer{AlwaysSend}
	r.Scan(ctx)
	if len(c.events) != 1 || c.keys[0] != "rbm_ffffffffffffffffffffffffffffffff" {
		t.Fatalf("events %d keys %v\n%s", len(c.events), c.keys, out.String())
	}
	e := c.events[0]
	if e["host_game"] != "fallout-4" || e["mod_id"] != "sanctuary-overhaul" || e["loader"] != "f4se" || e["build"] != "0.4" {
		t.Errorf("event %v", e)
	}
	if !strings.HasPrefix(e["message"].(string), "Crash: EXCEPTION_ACCESS_VIOLATION at Fallout4.exe+27BBA80\nwith Sanctuary Overhaul.esp records in use") {
		t.Errorf("message %s", e["message"])
	}
	if r.State.Consent != ConsentAlways {
		t.Error("always wasn't remembered")
	}
	if sent, _ := os.ReadFile(filepath.Join(dir, "sent.log")); !strings.Contains(string(sent), "sanctuary-overhaul") {
		t.Error("sent.log")
	}

	// 4. Offline: queued, then sent on the next pass
	c.status = 503
	write(t, filepath.Join(crashes, "crash-2026-12-18-22-00-00.log"), mustRead(t, "../../testdata/skyrim/crash-2026-12-18-20-15-03.log")+"\n")
	os.Chtimes(filepath.Join(crashes, "crash-2026-12-18-22-00-00.log"), old, old)
	r.Scan(ctx)
	if len(r.State.Queue) != 1 {
		t.Fatalf("queue %d", len(r.State.Queue))
	}
	saved := LoadState(dir)
	if len(saved.Queue) != 1 {
		t.Fatal("queue wasn't saved")
	}
	c.status = 200
	r.Scan(ctx)
	if len(r.State.Queue) != 0 || len(c.events) != 2 || c.events[1]["mod_id"] != "frostfall-tweaks" {
		t.Errorf("queue %d, events %d", len(r.State.Queue), len(c.events))
	}
	if len(asker.asked) != 2 {
		// asked about Fallout 4 only; the last Skyrim crash went out without asking
		t.Errorf("asked %d", len(asker.asked))
	}

	// 5. Never: nothing sent
	r.State.Consent = ConsentNever
	write(t, filepath.Join(crashes, "crash-2026-12-18-23-00-00.log"), mustRead(t, "../../testdata/skyrim/crash-2026-12-18-20-15-03.log")+"\n\n")
	os.Chtimes(filepath.Join(crashes, "crash-2026-12-18-23-00-00.log"), old, old)
	r.Scan(ctx)
	if len(c.events) != 2 {
		t.Error("sent while set to never")
	}
}

func TestScanCyberpunk(t *testing.T) {
	p, _, _, mo2 := fakePC(t)
	write(t, filepath.Join(mo2, "mods", "Night City Traffic", "Rainbow", "nct.json"),
		`{"rainbow":1,"id":"night-city-traffic","version":"0.9.2","key":"`+key+`","dlls":["NightCityTraffic.dll"],"paths":["r6/scripts/NightCityTraffic/"]}`)
	folder := filepath.Join(p.LocalAppData, "REDEngine", "ReportQueue", "Cyberpunk2077-20261218-201503-1234-5678")
	write(t, filepath.Join(folder, "Cyberpunk2077.dmp"), string(crashtest.Dump{
		Code: 0xC0000005, Address: 0x7FFA00011234,
		Modules: []crashtest.Module{
			{Path: `C:\Games\Cyberpunk 2077\bin\x64\Cyberpunk2077.exe`, Base: 0x7FF600000000, Size: 0x8000000, Version: [4]uint16{3, 0, 79, 11220}},
			{Path: `C:\Games\Cyberpunk 2077\red4ext\plugins\NightCityTraffic\NightCityTraffic.dll`, Base: 0x7FFA00000000, Size: 0x40000},
		},
	}.Build()))
	old := time.Now().Add(-10 * time.Minute)
	os.Chtimes(folder, old, old)

	c := &collector{}
	srv := httptest.NewServer(c)
	defer srv.Close()
	dir := t.TempDir()
	asker := &scripted{noticeOK: true}
	r := &Reporter{State: LoadState(dir), Dir: dir, Platform: p, Sender: report.NewSender(srv.URL), Asker: asker, Out: io.Discard, Now: time.Now, Only: "cyberpunk2077"}
	r.State.Development = true
	r.Scan(context.Background())
	if len(c.events) != 1 {
		t.Fatalf("events %d", len(c.events))
	}
	if len(asker.notices) != 1 || len(asker.asked) != 0 || !r.State.NoticeShown {
		t.Errorf("by default the first report shows the one-time notice and nothing asks: %d notices, %d asks", len(asker.notices), len(asker.asked))
	}
	e := c.events[0]
	if e["host_game"] != "cyberpunk-2077" || e["host_game_version"] != "3.0.79.11220" || e["loader"] != "red4ext" || e["environment"] != "development" ||
		!strings.HasPrefix(e["message"].(string), "Crash: EXCEPTION_ACCESS_VIOLATION in NightCityTraffic.dll+0011234") {
		t.Errorf("event %v", e)
	}
}

func TestOldCrashesAreLeftAlone(t *testing.T) {
	p, skyrim, _, _ := fakePC(t)
	write(t, filepath.Join(skyrim, "Data", "Rainbow", "f.json"), `{"rainbow":1,"id":"f","key":"`+key+`","dlls":["FrostfallTweaks.dll"]}`)
	path := filepath.Join(p.Documents, "My Games", "Skyrim Special Edition", "SKSE", "crash-2026-01-01-00-00-00.log")
	copyFile(t, "../../testdata/skyrim/crash-2026-12-18-20-15-03.log", path)
	ancient := time.Now().Add(-30 * 24 * time.Hour)
	os.Chtimes(path, ancient, ancient)
	asker := &scripted{}
	dir := t.TempDir()
	r := &Reporter{State: LoadState(dir), Dir: dir, Platform: p, Sender: report.NewSender("http://127.0.0.1:1"), Asker: asker, Out: io.Discard, Now: time.Now, MaxAge: 7 * 24 * time.Hour}
	r.Scan(context.Background())
	if len(asker.asked) != 0 {
		t.Error("asked about a month-old crash")
	}
}

func mustRead(t *testing.T, p string) string {
	raw, err := os.ReadFile(p)
	if err != nil {
		t.Fatal(err)
	}
	return string(raw)
}

func TestNoticeAndINI(t *testing.T) {
	p, skyrim, _, _ := fakePC(t)
	write(t, filepath.Join(skyrim, "Data", "Rainbow", "f.json"), `{"rainbow":1,"id":"f","key":"`+key+`","dlls":["FrostfallTweaks.dll"]}`)
	crashes := filepath.Join(p.Documents, "My Games", "Skyrim Special Edition", "SKSE")
	c := &collector{}
	srv := httptest.NewServer(c)
	defer srv.Close()
	dir := t.TempDir()
	asker := &scripted{noticeOK: false}
	iniPath := filepath.Join(t.TempDir(), "RainbowAnalytics.ini")
	write(t, iniPath, DefaultINI)
	r := &Reporter{State: LoadState(dir), Dir: dir, Platform: p, Sender: report.NewSender(srv.URL), Asker: asker, Out: io.Discard, Now: time.Now, INI: LoadINI(iniPath)}

	// Cancel on the one-time notice: nothing sent, reports off
	copyFile(t, "../../testdata/skyrim/crash-2026-12-18-20-15-03.log", filepath.Join(crashes, "crash-2026-12-18-20-15-03.log"))
	r.Scan(context.Background())
	if len(c.events) != 0 || len(asker.notices) != 1 || !strings.Contains(asker.notices[0], "SendCrashReports=false in "+iniPath) {
		t.Fatalf("events %d notices %v", len(c.events), asker.notices)
	}
	// The INI says send and don't ask: it wins over the stored "never", and the notice was already shown once
	r.State.NoticeShown = true
	copyFile(t, "../../testdata/skyrim/crash-2026-12-18-20-15-03.log", filepath.Join(crashes, "crash-2026-12-18-21-15-03.log"))
	r.Scan(context.Background())
	if len(c.events) != 1 {
		t.Fatalf("INI send: %d events", len(c.events))
	}
	// SendCrashReports=false: off
	write(t, iniPath, strings.Replace(DefaultINI, "SendCrashReports=true", "SendCrashReports=false ; off", 1))
	r.INI = LoadINI(iniPath)
	copyFile(t, "../../testdata/skyrim/crash-2026-12-18-20-15-03.log", filepath.Join(crashes, "crash-2026-12-18-22-15-03.log"))
	r.Scan(context.Background())
	if len(c.events) != 1 {
		t.Fatal("sent with SendCrashReports=false")
	}
	// AskBeforeSending=true: asked
	write(t, iniPath, strings.Replace(DefaultINI, "AskBeforeSending=false", "AskBeforeSending=true", 1))
	r.INI = LoadINI(iniPath)
	asker.answers = []Answer{No}
	copyFile(t, "../../testdata/skyrim/crash-2026-12-18-20-15-03.log", filepath.Join(crashes, "crash-2026-12-18-23-15-03.log"))
	r.Scan(context.Background())
	if len(asker.asked) != 1 || len(c.events) != 1 {
		t.Errorf("ask mode: asked %d, events %d", len(asker.asked), len(c.events))
	}
}
