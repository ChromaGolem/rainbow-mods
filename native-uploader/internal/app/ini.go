package app

import (
	"bufio"
	"os"
	"strings"
)

// INI is RainbowAnalytics.ini, shipped next to the game plugin, where players
// turn crash reports off with one line (the script extender plugin
// convention). Its settings win over the reporter's own state file.
type INI struct {
	Path   string
	Values map[string]string // lowercase key -> value
}

// DefaultINI is what the mod ships.
const DefaultINI = `; Rainbow Analytics: crash reports for the mods you play that use Rainbow.
;
; When a mod that uses Rainbow is part of a crash, its author gets a short report: where the game
; crashed, game, script extender and mod versions, your list of loaded mods, Windows version,
; graphics card and a random id for this game install. Never your name, accounts, saves, files
; or the crash log itself. Crashes that don't involve such a mod are never sent anywhere.
; Everything sent is listed in %LOCALAPPDATA%\RainbowCrashReporter\sent.log.

[Rainbow]
; false: never send crash reports
SendCrashReports=true
; true: ask with a Yes/No box after each crash instead of sending automatically
AskBeforeSending=false
`

// LoadINI reads an INI file; a missing file gives empty settings.
func LoadINI(path string) *INI {
	ini := &INI{Path: path, Values: map[string]string{}}
	f, err := os.Open(path)
	if err != nil {
		return ini
	}
	defer f.Close()
	s := bufio.NewScanner(f)
	for s.Scan() {
		line := strings.TrimSpace(s.Text())
		if line == "" || strings.HasPrefix(line, ";") || strings.HasPrefix(line, "#") || strings.HasPrefix(line, "[") {
			continue
		}
		if k, v, ok := strings.Cut(line, "="); ok {
			if i := strings.IndexAny(v, ";#"); i >= 0 {
				v = v[:i]
			}
			ini.Values[strings.ToLower(strings.TrimSpace(k))] = strings.TrimSpace(v)
		}
	}
	return ini
}

func (i *INI) flag(key string) (bool, bool) {
	if i == nil {
		return false, false
	}
	v, ok := i.Values[strings.ToLower(key)]
	if !ok {
		return false, false
	}
	switch strings.ToLower(v) {
	case "1", "true", "yes", "on":
		return true, true
	case "0", "false", "no", "off":
		return false, true
	}
	return false, false
}

// mode is the consent mode the INI sets, or "" when it doesn't say.
func (i *INI) mode() string {
	if send, ok := i.flag("SendCrashReports"); ok && !send {
		return ConsentNever
	}
	if ask, ok := i.flag("AskBeforeSending"); ok {
		if ask {
			return ConsentAsk
		}
		return ConsentAlways
	}
	return ""
}

// development: an author's own PC, set with Development=true.
func (i *INI) development() bool {
	dev, _ := i.flag("Development")
	return dev
}
