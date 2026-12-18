package app

import (
	"context"
	"encoding/json"
	"errors"
	"fmt"
	"io"
	"os"
	"path/filepath"
	"sort"
	"strconv"
	"strings"
	"time"

	"github.com/ChromaGolem/rainbow-mods/native-uploader/internal/crash"
	"github.com/ChromaGolem/rainbow-mods/native-uploader/internal/mods"
	"github.com/ChromaGolem/rainbow-mods/native-uploader/internal/report"
)

// Answer is the player's reply to "send this report?".
type Answer int

const (
	No Answer = iota
	Yes
	AlwaysSend // yes, and don't ask again
	NeverSend  // no, and don't ask again
)

// Asker asks the player about one crash. summary says in plain words what
// would be sent and to whom; preview is the file holding the exact JSON.
// Notice is the one-time notice before the first automatic report: false
// turns reports off.
type Asker interface {
	Ask(summary, preview string) Answer
	Notice(text, preview string) bool
}

// Reporter is one pass over the crash folders.
type Reporter struct {
	State    *State
	Dir      string // state folder
	Platform Platform
	Sender   *report.Sender
	Asker    Asker
	Out      io.Writer
	Now      func() time.Time
	// Crashes older than this are left alone (the first run doesn't dig up old crashes)
	MaxAge time.Duration
	// Only scan this game (set when a game's plugin started the reporter)
	Only string
	// Settings from RainbowAnalytics.ini next to the plugin; they win over the state file
	INI *INI
}

// Pending is one crash that involves registered mods.
type Pending struct {
	Install Install
	Report  *crash.Report
	Mods    []mods.Attribution
	Events  []report.Event
}

const settleTime = 60 * time.Second // crash files still being written are left for the next pass

// Scan finds new crashes, asks about each one that involves a registered mod
// and sends what the player agreed to. It also retries the queue.
func (r *Reporter) Scan(ctx context.Context) error {
	r.flushQueue(ctx)
	for _, in := range Discover(r.Platform, Overrides{GameDirs: r.State.GameDirs, MO2: r.State.MO2}) {
		if r.Only != "" && in.Game.Key != r.Only {
			continue
		}
		for _, cf := range r.crashFiles(in) {
			r.handle(ctx, in, cf)
			if err := r.State.Save(); err != nil {
				return err
			}
		}
	}
	return r.State.Save()
}

// crashFile is one crash log or report folder found in a crash folder.
type crashFile struct {
	path string
	key  string // its entry in State.Handled
	mod  time.Time
}

// crashFiles lists crash logs or report folders not yet handled, oldest first.
func (r *Reporter) crashFiles(in Install) []crashFile {
	var found []crashFile
	now := r.Now()
	for _, dir := range in.CrashDirs {
		items, err := os.ReadDir(dir.Path)
		if err != nil {
			continue
		}
		for _, item := range items {
			name := item.Name()
			if item.IsDir() != dir.Folders {
				continue
			}
			if ok, _ := filepath.Match(strings.ToLower(dir.Pattern), strings.ToLower(name)); !ok {
				continue
			}
			if !dir.Folders && !strings.HasSuffix(strings.ToLower(name), ".log") && !strings.HasSuffix(strings.ToLower(name), ".txt") {
				continue
			}
			info, err := item.Info()
			if err != nil {
				continue
			}
			full := filepath.Join(dir.Path, name)
			key := handledKey(in, full)
			if dir.Fixed() {
				// Rewritten every launch: each version of it is a different session
				key += "@" + strconv.FormatInt(info.ModTime().Unix(), 10)
			}
			if _, done := r.State.Handled[key]; done {
				continue
			}
			if now.Sub(info.ModTime()) < settleTime {
				continue
			}
			if r.MaxAge > 0 && now.Sub(info.ModTime()) > r.MaxAge {
				r.State.Handled[key] = now.Unix()
				continue
			}
			found = append(found, crashFile{full, key, info.ModTime()})
		}
	}
	sort.Slice(found, func(i, j int) bool { return found[i].mod.Before(found[j].mod) })
	return found
}

func handledKey(in Install, path string) string {
	return in.Game.Key + "|" + strings.ToLower(filepath.Base(path))
}

// Prepare reads one crash and works out which registered mods it belongs to.
// It returns nil when the file isn't a crash or no registered mod was involved.
func (r *Reporter) Prepare(in Install, file string) (*Pending, error) {
	rep, err := ReadCrash(in, file)
	if err != nil {
		return nil, err
	}
	return r.prepare(in, rep), nil
}

func (r *Reporter) prepare(in Install, rep *crash.Report) *Pending {
	if rep.Game != in.Game.Key {
		// The log names the game it came from; trust it over the folder
		if g, ok := GameByKey(rep.Game); ok {
			in.Game = g
		}
	}
	regs, _ := mods.Load(in.RainbowDirs)
	attributions := mods.Attribute(rep, regs)
	if len(attributions) == 0 {
		return nil
	}
	p := &Pending{Install: in, Report: rep, Mods: attributions}
	ctx := report.Context{InstallID: r.State.InstallID(in.Game.Key, in.Dir), HostGame: in.Game.Slug, Development: r.State.Development || r.INI.development()}
	for _, a := range attributions {
		p.Events = append(p.Events, report.Build(rep, a, ctx, r.Now()))
	}
	return p
}

// ReadCrash parses a crash file and adds log breadcrumbs from the same session.
func ReadCrash(in Install, file string) (*crash.Report, error) {
	rep, err := crash.Parse(in.Game.Format, in.Game.Key, file)
	if err != nil {
		return nil, err
	}
	switch {
	case in.Game.Format == crash.FormatREDengine:
		rep.ReadCyberpunkLogs(in.Dir)
	case in.PapyrusLog != "":
		rep.ReadPapyrusLog(in.PapyrusLog)
	}
	return rep, nil
}

func (r *Reporter) handle(ctx context.Context, in Install, cf crashFile) {
	file := cf.path
	defer func() { r.State.Handled[cf.key] = r.Now().Unix() }()
	rep, err := ReadCrash(in, file)
	if errors.Is(err, crash.ErrNotACrashLog) {
		return // e.g. CrashLogger.log from a session that ended normally
	}
	if err != nil {
		fmt.Fprintf(r.Out, "Skipped %s: %v\n", filepath.Base(file), err)
		return
	}
	// The same log can turn up twice (CrashLogger.log, then its copy in "Crash Logs")
	if in.Game.Format == crash.FormatCobb {
		seen := in.Game.Key + "|log:" + rep.Fingerprint
		if _, done := r.State.Handled[seen]; done {
			return
		}
		r.State.Handled[seen] = r.Now().Unix()
	}
	p := r.prepare(in, rep)
	if p == nil {
		fmt.Fprintf(r.Out, "%s crash %s: no mod using Rainbow was involved, so nothing was sent.\n", in.Game.Name, filepath.Base(file))
		return
	}

	preview := r.writePreview(p)
	mode := r.State.ConsentMode()
	if m := r.INI.mode(); m != "" {
		mode = m
	}
	send := mode == ConsentAlways
	if send && !r.State.NoticeShown {
		// The one-time notice: say what is sent and how to turn it off
		if r.Asker.Notice(NoticeText(p, r.INI), preview) {
			r.State.NoticeShown = true
		} else {
			send = false
			r.State.Consent = ConsentNever
		}
	}
	if mode == ConsentAsk {
		switch r.Asker.Ask(Summary(p), preview) {
		case Yes:
			send = true
		case AlwaysSend:
			send = true
			r.State.Consent = ConsentAlways
			r.State.NoticeShown = true // they've just read what is sent
		case NeverSend:
			r.State.Consent = ConsentNever
		}
	}
	if !send {
		fmt.Fprintf(r.Out, "Not sent: %s crash %s.\n", in.Game.Name, filepath.Base(file))
		return
	}
	for i, a := range p.Mods {
		r.State.Queue = append(r.State.Queue, Queued{Key: a.Mod.Key, Mod: a.Mod.DisplayName(), Event: p.Events[i]})
	}
	r.flushQueue(ctx)
}

// Summary is what the player reads before deciding.
func Summary(p *Pending) string {
	var b strings.Builder
	names := make([]string, len(p.Mods))
	for i, a := range p.Mods {
		names[i] = a.Mod.DisplayName()
	}
	when := p.Report.Time.Format("Jan 2 at 3:04 PM")
	fmt.Fprintf(&b, "%s crashed on %s, and %s was involved.\n\n", p.Install.Game.Name, when, joinNames(names))
	fmt.Fprintf(&b, "Send a crash report to %s?\n\n", plural(len(names), "the mod's author", "these mods' authors"))
	b.WriteString("What would be sent: the error and where it happened in the game's code, ")
	b.WriteString("the game, script extender and mod versions, your list of loaded mods and plugins, ")
	b.WriteString("Windows version and graphics card, and a random id for this game install. ")
	b.WriteString("Not sent: the crash log itself, your name, Steam account, save games or files.\n")
	for _, a := range p.Mods {
		fmt.Fprintf(&b, "\n- %s %s: %s", a.Mod.DisplayName(), a.Mod.Version, evidenceText(a))
	}
	return b.String()
}

// NoticeText is the one-time notice shown before the first automatic report.
func NoticeText(p *Pending, ini *INI) string {
	var b strings.Builder
	names := make([]string, len(p.Mods))
	for i, a := range p.Mods {
		names[i] = a.Mod.DisplayName()
	}
	fmt.Fprintf(&b, "%s crashed, and %s was part of it. Rainbow Analytics will send %s a crash report so the crash can be fixed, and will do the same after future crashes.\n\n",
		p.Install.Game.Name, joinNames(names), plural(len(names), "its author", "their authors"))
	b.WriteString("Sent: where the game crashed, game, script extender and mod versions, your list of loaded mods and plugins, Windows version, graphics card and a random id for this game install. ")
	b.WriteString("Never sent: your name, accounts, saves, files or the crash log itself. Crashes that don't involve a mod using Rainbow are never sent.\n\n")
	where := "RainbowAnalytics.ini"
	if ini != nil && ini.Path != "" {
		where = ini.Path
	}
	fmt.Fprintf(&b, "To turn crash reports off, set SendCrashReports=false in %s, or press Cancel now.", where)
	return b.String()
}

func evidenceText(a mods.Attribution) string {
	switch a.Evidence {
	case mods.CrashedIn:
		return "the crash happened inside " + a.Frames[0].Module
	case mods.CallStack:
		return a.Frames[0].Module + " was in the call stack"
	case mods.OnStack:
		return a.Frames[0].Module + " was on the crashing thread's stack"
	default:
		return strings.Join(a.Plugins, ", ") + " records were in use"
	}
}

func joinNames(names []string) string {
	switch len(names) {
	case 1:
		return names[0]
	case 2:
		return names[0] + " and " + names[1]
	}
	return strings.Join(names[:len(names)-1], ", ") + " and " + names[len(names)-1]
}

func plural(n int, one, many string) string {
	if n == 1 {
		return one
	}
	return many
}

// writePreview saves exactly what would be sent, for the player to read.
func (r *Reporter) writePreview(p *Pending) string {
	dir := filepath.Join(r.Dir, "reports")
	os.MkdirAll(dir, 0o755)
	name := fmt.Sprintf("%s-%s-%s.json", r.Now().Format("20060102-150405"), p.Install.Game.Key, p.Report.Fingerprint)
	path := filepath.Join(dir, name)
	raw, _ := json.MarshalIndent(p.Events, "", "  ")
	os.WriteFile(path, raw, 0o644)
	return path
}

// FlushQueue sends reports queued while offline.
func (r *Reporter) FlushQueue(ctx context.Context) {
	r.flushQueue(ctx)
	r.State.Save()
}

// flushQueue sends queued events, one batch per mod key.
func (r *Reporter) flushQueue(ctx context.Context) {
	if len(r.State.Queue) == 0 {
		return
	}
	now := r.Now()
	byKey := map[string][]int{}
	var keys []string
	for i, q := range r.State.Queue {
		if _, ok := byKey[q.Key]; !ok {
			keys = append(keys, q.Key)
		}
		byKey[q.Key] = append(byKey[q.Key], i)
	}
	drop := map[int]bool{}
	for _, key := range keys {
		if until := r.State.PausedUntil[key]; until > now.Unix() {
			continue
		}
		delete(r.State.PausedUntil, key)
		idx := byKey[key]
		events := make([]report.Event, len(idx))
		for j, i := range idx {
			events[j] = r.State.Queue[i].Event
		}
		res := r.Sender.Send(ctx, key, events)
		name := r.State.Queue[idx[0]].Mod
		switch res.Outcome {
		case report.Sent, report.Rejected:
			for _, i := range idx {
				drop[i] = true
			}
		case report.RateLimited:
			for _, i := range idx {
				drop[i] = true
			}
			r.State.PausedUntil[key] = now.Add(res.RetryAfter).Unix()
		case report.Retry:
			if res.RetryAfter > 0 {
				r.State.PausedUntil[key] = now.Add(res.RetryAfter).Unix()
			}
		}
		fmt.Fprintf(r.Out, "Report for %s: %s.\n", name, res)
		if res.Outcome == report.Sent || res.Outcome == report.RateLimited {
			r.logSent(name, events)
		}
	}
	var keep []Queued
	for i, q := range r.State.Queue {
		if !drop[i] {
			keep = append(keep, q)
		}
	}
	r.State.Queue = keep
}

// logSent appends to sent.log, so the player can always see what left their PC.
func (r *Reporter) logSent(mod string, events []report.Event) {
	f, err := os.OpenFile(filepath.Join(r.Dir, "sent.log"), os.O_CREATE|os.O_APPEND|os.O_WRONLY, 0o644)
	if err != nil {
		return
	}
	defer f.Close()
	for _, e := range events {
		raw, _ := json.Marshal(e)
		fmt.Fprintf(f, "%s %s %s\n", r.Now().Format(time.RFC3339), mod, raw)
	}
}
