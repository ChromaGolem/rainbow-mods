package report_test

import (
	"bytes"
	"compress/gzip"
	"context"
	"crypto/hmac"
	"crypto/sha256"
	"encoding/base64"
	"encoding/json"
	"io"
	"net/http"
	"net/http/httptest"
	"os"
	"strings"
	"testing"
	"time"

	"github.com/ChromaGolem/rainbow-mods/native-uploader/internal/crash"
	"github.com/ChromaGolem/rainbow-mods/native-uploader/internal/mods"
	"github.com/ChromaGolem/rainbow-mods/native-uploader/internal/report"
)

const key = "rbm_0123456789abcdef0123456789abcdef"

func TestModpackHashVector(t *testing.T) {
	// The contract's test vector
	got := report.ModpackHash([]report.Mod{{ID: "B", Version: "2"}, {ID: "a", Version: "1.0"}, {ID: "b", Version: "2"}})
	if got != "a754b323def5d248" {
		t.Errorf("hash %s", got)
	}
	if report.ModpackHash(nil) != "" {
		t.Error("no list, no hash")
	}
}

func skyrimCrash(t *testing.T) (*crash.Report, mods.Attribution) {
	path := "../../testdata/skyrim/crash-2026-12-18-20-15-03.log"
	raw, _ := os.ReadFile(path)
	r, err := crash.ParseCrashLog(path, raw)
	if err != nil {
		t.Fatal(err)
	}
	r.Log = []crash.LogLine{{Source: "papyrus", Level: "error", Text: `error: file C:\Users\Jane Doe\Documents\x.txt missing`, Path: "papyrus:FFT_Main"}}
	reg := &mods.Registration{Format: 1, ID: "frostfall-tweaks", Name: "Frostfall Tweaks", Version: "2.1.0", Key: key, DLLs: []string{"FrostfallTweaks.dll"}, Scripts: []string{"FFT_*"}}
	a := mods.Attribute(r, []*mods.Registration{reg})
	if len(a) != 1 {
		t.Fatal("not attributed")
	}
	return r, a[0]
}

func TestBuild(t *testing.T) {
	r, a := skyrimCrash(t)
	now := time.Date(2026, 12, 19, 0, 0, 0, 0, time.UTC)
	e := report.Build(r, a, report.Context{InstallID: "install-1", HostGame: "skyrim"}, now)

	want := map[string]any{
		"category": "error", "severity": "critical", "user_id": "install-1", "platform": "windows",
		"os_version": "windows 10.0.22631", "build": "2.1.0", "sdk_version": "rainbow-native-uploader " + report.Version,
		"host_game": "skyrim", "mod_id": "frostfall-tweaks", "host_game_version": "1.6.1170",
		"loader": "skse", "client_ts": r.Time.Unix(),
	}
	for k, v := range want {
		if e[k] != v {
			t.Errorf("%s = %#v, want %#v", k, e[k], v)
		}
	}
	if _, ok := e["loader_version"]; ok {
		t.Error("empty fields are left out")
	}
	if _, ok := e["environment"]; ok {
		t.Error("players' crashes aren't development data")
	}
	list := e["mods"].([]report.Mod)
	if len(list) != 9 || list[0] != (report.Mod{ID: "FrostfallTweaks.dll", Version: "2.1.0"}) || list[8].ID != "Lantern Tweaks.esl" {
		t.Errorf("mods %+v", list)
	}
	if e["modpack_hash"] != report.ModpackHash(list) {
		t.Error("hash matches the list")
	}
	msg := e["message"].(string)
	if !strings.HasPrefix(msg, "Crash: EXCEPTION_ACCESS_VIOLATION in FrostfallTweaks.dll+0013C4D\n\nCall stack:\n  at FrostfallTweaks.dll+0013C4D\n") ||
		!strings.Contains(msg, "  at SkyrimSE.exe+0CD8F74 (68617+0x34)") {
		t.Errorf("message:\n%s", msg)
	}
	crumbs := e["breadcrumbs"].([]map[string]any)
	if len(crumbs) != 1 || crumbs[0]["message"] != `error: file C:\Users\<user>\Documents\x.txt missing` || crumbs[0]["category"] != "papyrus" {
		t.Errorf("breadcrumbs %+v", crumbs)
	}
	fields := e["custom_fields"].(map[string]any)
	if fields["attribution"] != "crashed_in" || fields["crash_site"] != "FrostfallTweaks.dll+0013C4D" || fields["gpu"] != "Nvidia GA104 [GeForce RTX 3070]" {
		t.Errorf("fields %+v", fields)
	}

	// The same crash builds the same ids (a resend is recognisable), a different install different ones
	again := report.Build(r, a, report.Context{InstallID: "install-1", HostGame: "skyrim"}, now)
	other := report.Build(r, a, report.Context{InstallID: "install-2", HostGame: "skyrim", Development: true}, now)
	if again["event_uuid"] != e["event_uuid"] || other["event_uuid"] == e["event_uuid"] {
		t.Error("event ids")
	}
	if other["environment"] != "development" {
		t.Error("development flag")
	}
	if raw, _ := json.Marshal(e); strings.Contains(string(raw), "Jane") {
		t.Error("user name leaked")
	}
}

func TestMessageShapes(t *testing.T) {
	r := &crash.Report{
		Exception: "EXCEPTION_ACCESS_VIOLATION",
		Address:   crash.Frame{Module: "Fallout4.exe", Offset: 0x27BBA80, Function: "1016072+0x20"},
	}
	reg := &mods.Registration{ID: "x"}
	got := report.Message(r, mods.Attribution{Mod: reg, Evidence: mods.Records, Plugins: []string{"Sanctuary Overhaul.esp"}})
	if got != "Crash: EXCEPTION_ACCESS_VIOLATION at Fallout4.exe+27BBA80\nwith Sanctuary Overhaul.esp records in use" {
		t.Errorf("records:\n%s", got)
	}
	r.Stack = []crash.Frame{{Module: "Mod.dll", Offset: 0x10}}
	got = report.Message(r, mods.Attribution{Mod: reg, Evidence: mods.OnStack, Frames: r.Stack})
	if !strings.HasPrefix(got, "Crash: EXCEPTION_ACCESS_VIOLATION at Fallout4.exe+27BBA80\nvia Mod.dll+0000010\n\nReturn addresses on the stack") {
		t.Errorf("stack:\n%s", got)
	}
}

func TestSender(t *testing.T) {
	var status int
	var reply string
	var got []map[string]any
	srv := httptest.NewServer(http.HandlerFunc(func(w http.ResponseWriter, req *http.Request) {
		raw, _ := io.ReadAll(req.Body)
		if req.URL.Path != "/v2/"+key+"/events" || req.Header.Get("Content-Encoding") != "gzip" {
			t.Errorf("request %s %v", req.URL.Path, req.Header)
		}
		mac := hmac.New(sha256.New, []byte(key))
		mac.Write(raw)
		if req.Header.Get("Authorization") != base64.StdEncoding.EncodeToString(mac.Sum(nil)) {
			t.Error("signature")
		}
		zr, _ := gzip.NewReader(bytes.NewReader(raw))
		body, _ := io.ReadAll(zr)
		json.Unmarshal(body, &got)
		if status == 200 && strings.Contains(reply, "rate_limited") {
			w.Header().Set("Retry-After", "120")
		}
		w.WriteHeader(status)
		io.WriteString(w, reply)
	}))
	defer srv.Close()
	s := report.NewSender(srv.URL + "/")
	events := []report.Event{{"category": "error", "message": "x"}}

	cases := []struct {
		status  int
		reply   string
		outcome report.Outcome
	}{
		{200, `{}`, report.Sent},
		{200, `{"rate_limited":true,"retry_after":60,"dropped":1}`, report.RateLimited},
		{401, `{"error":"Unauthorized"}`, report.Rejected},
		{400, `{"errors":[]}`, report.Rejected},
		{503, ``, report.Retry},
		{429, ``, report.Retry},
	}
	for _, c := range cases {
		status, reply = c.status, c.reply
		res := s.Send(context.Background(), key, events)
		if res.Outcome != c.outcome {
			t.Errorf("%d %s: outcome %v", c.status, c.reply, res.Outcome)
		}
		if c.outcome == report.RateLimited && res.RetryAfter != 120*time.Second {
			t.Errorf("Retry-After header wins: %v", res.RetryAfter)
		}
	}
	if len(got) != 1 || got[0]["message"] != "x" {
		t.Errorf("body %v", got)
	}

	srv.Close()
	if res := s.Send(context.Background(), key, events); res.Outcome != report.Retry {
		t.Errorf("offline: %v", res)
	}
}
