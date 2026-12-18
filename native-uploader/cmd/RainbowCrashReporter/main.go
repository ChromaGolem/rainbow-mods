// Rainbow Crash Reporter: tells mod authors when their Skyrim, Fallout 4 or
// Cyberpunk 2077 mod is involved in a crash, if the player agrees.
//
//	RainbowCrashReporter.exe                    look for new crashes now (asks before sending anything)
//	RainbowCrashReporter.exe run -- <game exe>  start the game, then look for crashes when it closes
//	RainbowCrashReporter.exe watch              keep looking in the background
//	RainbowCrashReporter.exe settings [name value]
//	RainbowCrashReporter.exe check [crash log]  for mod authors: check registration files, preview a report
//	RainbowCrashReporter.exe test <mod id>      for mod authors: send a test crash to Development data
package main

import (
	"bufio"
	"context"
	"encoding/json"
	"fmt"
	"io"
	"os"
	"os/exec"
	"os/signal"
	"path/filepath"
	"sort"
	"strings"
	"time"

	"github.com/ChromaGolem/rainbow-mods/native-uploader/internal/app"
	"github.com/ChromaGolem/rainbow-mods/native-uploader/internal/crash"
	"github.com/ChromaGolem/rainbow-mods/native-uploader/internal/mods"
	"github.com/ChromaGolem/rainbow-mods/native-uploader/internal/report"
)

const firstRunMaxAge = 7 * 24 * time.Hour

func main() {
	os.Exit(run(os.Args[1:], os.Stdin, os.Stdout))
}

func run(args []string, stdin io.Reader, out io.Writer) int {
	ctx, stop := signal.NotifyContext(context.Background(), os.Interrupt)
	defer stop()

	platform := app.CurrentPlatform()
	dir := app.Dir(platform)
	state := app.LoadState(dir)
	host := os.Getenv("RAINBOW_HOST")
	if host == "" {
		host = state.Host
	}
	in := bufio.NewReader(stdin)
	r := &app.Reporter{
		State: state, Dir: dir, Platform: platform, Sender: report.NewSender(host),
		Asker: app.ConsoleAsker{In: in, Out: out}, Out: out, Now: time.Now, MaxAge: firstRunMaxAge,
	}

	cmd := ""
	if len(args) > 0 {
		cmd, args = args[0], args[1:]
	}
	switch cmd {
	case "", "scan":
		gui := len(args) > 0 && args[0] == "--gui"
		if gui {
			r.Asker = app.GUIAsker()
		} else {
			intro(r, in, out)
		}
		if err := r.Scan(ctx); err != nil {
			fmt.Fprintln(out, "Couldn't save settings:", err)
			return 1
		}
		if !gui && cmd == "" {
			fmt.Fprint(out, "\nDone. Press Enter to close.")
			in.ReadString('\n')
		}
	case "game-session":
		return gameSession(ctx, r, args, out)
	case "run":
		return runGame(ctx, r, args, out)
	case "watch":
		r.Asker = app.GUIAsker()
		fmt.Fprintln(out, "Watching for crashes. Close this window or press Ctrl+C to stop.")
		for {
			if err := r.Scan(ctx); err != nil {
				fmt.Fprintln(out, err)
			}
			select {
			case <-ctx.Done():
				return 0
			case <-time.After(30 * time.Second):
			}
		}
	case "settings":
		return settings(state, args, out)
	case "check":
		return check(r, args, out)
	case "test":
		return sendTest(ctx, r, args, out)
	case "version", "--version":
		fmt.Fprintln(out, report.SDKVersion)
	case "help", "--help", "-h", "/?":
		help(out)
	default:
		fmt.Fprintf(out, "Unknown command %q.\n\n", cmd)
		help(out)
		return 2
	}
	return 0
}

func help(out io.Writer) {
	fmt.Fprint(out, `Rainbow Crash Reporter `+report.Version+`
Tells mod authors when their mod is involved in a crash, if you agree.

  RainbowCrashReporter.exe                     look for new crashes now
  RainbowCrashReporter.exe run -- <game exe>   start the game (or skse64_loader.exe, f4se_loader.exe),
                                               then look for crashes once it closes
  RainbowCrashReporter.exe watch               keep looking while this window is open
  RainbowCrashReporter.exe settings            show settings
  RainbowCrashReporter.exe settings consent ask|always|never
  RainbowCrashReporter.exe settings game-dir <skyrimse|skyrimvr|fallout4|fallout4vr|cyberpunk2077> <folder>
  RainbowCrashReporter.exe settings mo2 <portable Mod Organizer 2 instance folder>

For mod authors:
  RainbowCrashReporter.exe check [crash log or report folder]   check registration files, preview the report
  RainbowCrashReporter.exe test <mod id>       send a test crash to the mod's Development data
  RainbowCrashReporter.exe settings development on|off   send this PC's reports to Development data

Source and docs: https://rainbowanalytics.gg/mods
`)
}

// intro explains what the reporter does and asks how to handle reports, the first time.
func intro(r *app.Reporter, in *bufio.Reader, out io.Writer) {
	fmt.Fprintf(out, "Rainbow Crash Reporter %s\n\n", report.Version)
	installs := app.Discover(r.Platform, app.Overrides{GameDirs: r.State.GameDirs, MO2: r.State.MO2})
	if len(installs) == 0 {
		fmt.Fprintln(out, "No Skyrim, Fallout 4 or Cyberpunk 2077 install found. Point to one with:")
		fmt.Fprintln(out, "  RainbowCrashReporter.exe settings game-dir <game> <folder>")
		return
	}
	for _, i := range installs {
		regs, _ := mods.Load(i.RainbowDirs)
		where := i.Dir
		if where == "" {
			where = "game folder not found; crash logs only"
		}
		fmt.Fprintf(out, "Found %s (%s): %d %s using Rainbow.\n", i.Game.Name, where, len(regs), pluralWord(len(regs), "mod", "mods"))
	}
	if r.State.Consent != "" {
		fmt.Fprintf(out, "\nReports: %s. Change with: RainbowCrashReporter.exe settings consent ask|always|never\n", consentText(r.State.ConsentMode()))
		return
	}
	fmt.Fprint(out, `
When the game crashes and a mod that uses Rainbow was involved, this tool can send that
mod's author a short crash report: where the game crashed, game and mod versions, your list of
loaded mods, Windows version and graphics card. Never your name, accounts, saves or the full log.
Crashes that don't involve such a mod are never sent anywhere.

How should reports be handled?
  [1] Ask me each time (recommended)
  [2] Send them without asking
  [3] Never send
Choose 1, 2 or 3: `)
	line, _ := in.ReadString('\n')
	switch strings.TrimSpace(line) {
	case "2":
		r.State.Consent = app.ConsentAlways
	case "3":
		r.State.Consent = app.ConsentNever
	default:
		r.State.Consent = app.ConsentAsk
	}
	fmt.Fprintf(out, "Reports: %s.\n\n", consentText(r.State.ConsentMode()))
	r.State.Save()
}

func consentText(mode string) string {
	switch mode {
	case app.ConsentAlways:
		return "sent without asking"
	case app.ConsentNever:
		return "never sent"
	}
	return "you're asked each time"
}

func pluralWord(n int, one, many string) string {
	if n == 1 {
		return one
	}
	return many
}

// runGame starts the game, waits for it (and the game process a script
// extender loader starts) to close, then looks for crashes.
func runGame(ctx context.Context, r *app.Reporter, args []string, out io.Writer) int {
	if len(args) > 0 && args[0] == "--" {
		args = args[1:]
	}
	if len(args) == 0 {
		fmt.Fprintln(out, "Usage: RainbowCrashReporter.exe run -- <game or loader exe> [arguments]")
		return 2
	}
	r.Asker = app.GUIAsker()
	exe, _ := filepath.Abs(args[0])
	game, gameDir, ok := app.GameForExe(exe)
	if ok && r.State.GameDirs[game.Key] == "" {
		r.State.GameDirs[game.Key] = gameDir
	}
	cmd := exec.Command(exe, args[1:]...)
	cmd.Dir = filepath.Dir(exe)
	cmd.Stdout, cmd.Stderr = os.Stdout, os.Stderr
	if err := cmd.Run(); err != nil {
		fmt.Fprintln(out, "The game exited with:", err)
	}
	// skse64_loader.exe and friends exit as soon as the game starts
	if ok {
		for app.Running(game.Exes) {
			select {
			case <-ctx.Done():
				return 0
			case <-time.After(2 * time.Second):
			}
		}
	}
	// Crash loggers and REDengine's reporter finish writing after the game is gone
	deadline := time.Now().Add(90 * time.Second)
	for {
		r.Now = func() time.Time { return time.Now().Add(time.Minute) } // don't wait for files to settle
		if err := r.Scan(ctx); err != nil {
			fmt.Fprintln(out, err)
			return 1
		}
		if time.Now().After(deadline) {
			return 0
		}
		select {
		case <-ctx.Done():
			return 0
		case <-time.After(15 * time.Second):
		}
	}
}

// gameSession is how the Rainbow Analytics game plugin (SKSE, F4SE, RED4ext)
// runs the reporter: started hidden when the game starts, it sends anything
// queued, waits for the game to close, then reads the crash files that
// session left. The player never starts it themselves.
//
//	RainbowCrashReporter.exe game-session --game-exe <path> --pid <game pid> --ini <RainbowAnalytics.ini>
func gameSession(ctx context.Context, r *app.Reporter, args []string, out io.Writer) int {
	var exe, ini string
	pid := 0
	for i := 0; i+1 < len(args); i += 2 {
		switch args[i] {
		case "--game-exe":
			exe = args[i+1]
		case "--pid":
			fmt.Sscan(args[i+1], &pid)
		case "--ini":
			ini = args[i+1]
		}
	}
	game, dir, ok := app.GameForExe(exe)
	if !ok {
		fmt.Fprintln(out, "Not a supported game:", exe)
		return 2
	}
	r.State.GameDirs[game.Key] = dir
	r.Only = game.Key
	r.Asker = app.GUIAsker()
	if ini != "" {
		r.INI = app.LoadINI(ini)
	}
	r.FlushQueue(ctx)

	code, watched := app.WaitForExit(pid)
	// Crash files are complete once the game is gone, so don't wait for them to settle
	r.Now = func() time.Time { return time.Now().Add(2 * time.Minute) }
	tries := 1
	if !watched || code != 0 {
		// A crash: Cyberpunk's crash reporter writes its folder a few seconds after the game is gone
		tries = 7
	}
	for i := 0; i < tries; i++ {
		if i > 0 {
			select {
			case <-ctx.Done():
				return 0
			case <-time.After(5 * time.Second):
			}
		}
		if ini != "" {
			r.INI = app.LoadINI(ini) // the player may have changed it while playing
		}
		if err := r.Scan(ctx); err != nil {
			fmt.Fprintln(out, err)
			return 1
		}
	}
	return 0
}

func settings(s *app.State, args []string, out io.Writer) int {
	if len(args) >= 2 {
		switch args[0] {
		case "consent":
			switch args[1] {
			case app.ConsentAsk, app.ConsentAlways, app.ConsentNever:
				s.Consent = args[1]
				s.NoticeShown = s.NoticeShown || args[1] == app.ConsentAlways // chosen knowingly
			default:
				fmt.Fprintln(out, "consent is ask, always or never")
				return 2
			}
		case "development":
			s.Development = args[1] == "on" || args[1] == "true"
		case "host":
			s.Host = strings.TrimRight(args[1], "/")
		case "game-dir":
			if len(args) < 3 {
				fmt.Fprintln(out, "Usage: settings game-dir <game> <folder>")
				return 2
			}
			if _, ok := app.GameByKey(args[1]); !ok {
				fmt.Fprintln(out, "Games: skyrimse, skyrimvr, fallout4, fallout4vr, cyberpunk2077")
				return 2
			}
			s.GameDirs[args[1]] = args[2]
		case "mo2":
			s.MO2 = append(s.MO2, args[1])
		default:
			fmt.Fprintf(out, "Unknown setting %q\n", args[0])
			return 2
		}
		if err := s.Save(); err != nil {
			fmt.Fprintln(out, err)
			return 1
		}
	}
	fmt.Fprintf(out, "consent: %s\ndevelopment: %v\n", s.ConsentMode(), s.Development)
	if s.Host != "" {
		fmt.Fprintf(out, "host: %s\n", s.Host)
	}
	keys := make([]string, 0, len(s.GameDirs))
	for k := range s.GameDirs {
		keys = append(keys, k)
	}
	sort.Strings(keys)
	for _, k := range keys {
		fmt.Fprintf(out, "game-dir %s: %s\n", k, s.GameDirs[k])
	}
	for _, m := range s.MO2 {
		fmt.Fprintf(out, "mo2: %s\n", m)
	}
	fmt.Fprintf(out, "queued reports: %d\n", len(s.Queue))
	return 0
}

// check lists installs, registration files and their problems; with a crash
// file, prints the events that crash would send (sends nothing).
func check(r *app.Reporter, args []string, out io.Writer) int {
	installs := app.Discover(r.Platform, app.Overrides{GameDirs: r.State.GameDirs, MO2: r.State.MO2})
	status := 0
	for _, i := range installs {
		fmt.Fprintf(out, "%s\n  game folder: %s\n", i.Game.Name, orNone(i.Dir))
		for _, d := range i.CrashDirs {
			fmt.Fprintf(out, "  crash folder: %s\n", d)
		}
		regs, problems := mods.Load(i.RainbowDirs)
		for _, reg := range regs {
			fmt.Fprintf(out, "  ok   %s %s (%s)\n", reg.DisplayName(), reg.Version, reg.File)
		}
		for _, p := range problems {
			fmt.Fprintf(out, "  FAIL %s: %v\n", p.File, p.Err)
			status = 1
		}
	}
	if len(args) == 0 {
		return status
	}

	file, _ := filepath.Abs(args[0])
	var target app.Install
	for _, i := range installs {
		target = i
		if i.Game.Loader == "red4ext" {
			if info, err := os.Stat(file); err == nil && info.IsDir() {
				break
			}
			continue
		}
		raw, _ := os.ReadFile(file)
		if rep, err := crash.ParseCrashLog(file, raw); err == nil && rep.Game == i.Game.Key {
			break
		}
	}
	if target.Game.Key == "" {
		fmt.Fprintln(out, "No game found to check this crash against. Set one with: settings game-dir <game> <folder>")
		return 1
	}
	p, err := r.Prepare(target, file)
	if err != nil {
		fmt.Fprintln(out, "Couldn't read the crash:", err)
		return 1
	}
	if p == nil {
		fmt.Fprintln(out, "\nNo registered mod was involved in this crash: nothing would be sent.")
		return status
	}
	fmt.Fprintf(out, "\n%s\n\nEvents that would be sent:\n", app.Summary(p))
	raw, _ := json.MarshalIndent(p.Events, "", "  ")
	fmt.Fprintf(out, "%s\n", raw)
	return status
}

// sendTest sends one made-up crash for a registered mod to Development data,
// so authors can see their key works.
func sendTest(ctx context.Context, r *app.Reporter, args []string, out io.Writer) int {
	if len(args) == 0 {
		fmt.Fprintln(out, "Usage: RainbowCrashReporter.exe test <mod id>")
		return 2
	}
	for _, in := range app.Discover(r.Platform, app.Overrides{GameDirs: r.State.GameDirs, MO2: r.State.MO2}) {
		regs, _ := mods.Load(in.RainbowDirs)
		for _, reg := range regs {
			if !strings.EqualFold(reg.ID, args[0]) {
				continue
			}
			rep := testCrash(in, reg)
			a := mods.Attribute(rep, []*mods.Registration{reg})
			if len(a) == 0 {
				fmt.Fprintln(out, "The registration lists no DLL or plugin to test with.")
				return 1
			}
			e := report.Build(rep, a[0], report.Context{
				InstallID: r.State.InstallID(in.Game.Key, in.Dir), HostGame: in.Game.Slug, Development: true,
			}, time.Now())
			res := r.Sender.Send(ctx, reg.Key, []report.Event{e})
			fmt.Fprintf(out, "Test crash for %s: %s.\n", reg.DisplayName(), res)
			if res.Outcome != report.Sent {
				return 1
			}
			fmt.Fprintln(out, "Open the mod in Rainbow and switch to Development data to see it under Errors.")
			r.State.Save()
			return 0
		}
	}
	fmt.Fprintf(out, "No registration file with id %q found. Run check to see what was found.\n", args[0])
	return 1
}

func testCrash(in app.Install, reg *mods.Registration) *crash.Report {
	rep := &crash.Report{
		Game: in.Game.Key, Loader: in.Game.Loader, Source: "Rainbow Crash Reporter test",
		Fingerprint: fmt.Sprintf("test-%d", time.Now().UnixNano()), Time: time.Now(),
		Exception: "TEST_CRASH", Address: crash.Frame{Module: in.Game.Exes[0], Offset: 0x1234},
		OS: "Microsoft Windows v10.0",
	}
	if len(reg.DLLs) > 0 && !strings.ContainsAny(reg.DLLs[0], "*?[") {
		rep.CallStack = []crash.Frame{rep.Address, {Module: reg.DLLs[0], Offset: 0x42}}
	} else if len(reg.Plugins) > 0 {
		rep.PluginRefs = []string{reg.Plugins[0]}
	}
	return rep
}

func orNone(s string) string {
	if s == "" {
		return "(not found)"
	}
	return s
}
