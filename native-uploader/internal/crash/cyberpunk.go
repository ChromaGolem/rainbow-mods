package crash

import (
	"crypto/sha256"
	"encoding/hex"
	"errors"
	"os"
	"path/filepath"
	"regexp"
	"sort"
	"strconv"
	"strings"
	"time"
)

// Cyberpunk 2077's own crash reporter leaves one folder per crash in
// %LOCALAPPDATA%\REDEngine\ReportQueue named Cyberpunk2077-YYYYMMDD-HHMMSS-<pid>-<tid>:
// stacktrace.txt (the engine's reason, a few lines), report.txt, attch\ (the
// game's log) and Cyberpunk2077.dmp. The dump says which module crashed,
// which is how a crash is tied to a RED4ext plugin. The dump stays on the
// player's machine; only module names and offsets are read from it.

var (
	redFolderTime = regexp.MustCompile(`(\d{4})(\d{2})(\d{2})-(\d{2})(\d{2})(\d{2})`)
	redField      = regexp.MustCompile(`(?mi)^(Error reason|Expression|Message):\s*(.*?)\s*$`)
)

// IsREDReportFolder says whether a ReportQueue entry is a Cyberpunk 2077 crash.
func IsREDReportFolder(name string) bool {
	return strings.HasPrefix(strings.ToLower(name), "cyberpunk2077")
}

// ParseREDReport reads one ReportQueue folder.
func ParseREDReport(folder string) (*Report, error) {
	dumpPath := filepath.Join(folder, "Cyberpunk2077.dmp")
	if _, err := os.Stat(dumpPath); err != nil {
		matches, _ := filepath.Glob(filepath.Join(folder, "*.dmp"))
		if len(matches) == 0 {
			return nil, errors.New("no crash dump in " + filepath.Base(folder))
		}
		dumpPath = matches[0]
	}
	raw, err := os.ReadFile(dumpPath)
	if err != nil {
		return nil, err
	}
	dump, err := ParseMinidump(raw)
	if err != nil {
		return nil, err
	}

	sum := sha256.Sum256([]byte(filepath.Base(folder)))
	r := &Report{
		Game:        "cyberpunk2077",
		Loader:      "red4ext",
		Source:      "REDengine crash dump",
		File:        folder,
		Fingerprint: hex.EncodeToString(sum[:8]),
		Exception:   ExceptionName(dump.ExceptionCode),
		Stack:       dump.Stack,
	}
	if f, ok := dump.Locate(dump.ExceptionAddress); ok {
		r.Address = f
	}
	if m, ok := dump.Module("Cyberpunk2077.exe"); ok {
		r.GameVersion = m.Version
	}
	if m, ok := dump.Module("RED4ext.dll"); ok {
		r.LoaderVersion = m.Version
	}
	for _, m := range dump.Modules {
		if p := strings.ToLower(strings.ReplaceAll(m.Path, "\\", "/")); strings.Contains(p, "/red4ext/plugins/") || strings.Contains(p, "/cyber_engine_tweaks") {
			r.NativePlugins = append(r.NativePlugins, LoadedFile{Name: m.Name(), Version: m.Version})
		}
	}
	if m := redFolderTime.FindStringSubmatch(filepath.Base(folder)); m != nil {
		n := make([]int, 6)
		for i := range n {
			n[i], _ = strconv.Atoi(m[i+1])
		}
		r.Time = time.Date(n[0], time.Month(n[1]), n[2], n[3], n[4], n[5], 0, time.Local)
	}

	// The engine's own reason, when it gave one ("Error reason: Unhandled exception")
	if text, err := os.ReadFile(filepath.Join(folder, "stacktrace.txt")); err == nil {
		for _, m := range redField.FindAllStringSubmatch(string(text), -1) {
			if strings.EqualFold(m[1], "Error reason") && m[2] != "" && !strings.EqualFold(m[2], "Unhandled exception") {
				r.Exception = strings.TrimSpace(m[2])
				break
			}
		}
	}
	return r, nil
}

// Framework logs in the game folder, read for breadcrumbs: lines that point
// at a mod's files (a CET mod folder, a redscript file, a RED4ext plugin, an
// archive, a TweakXL tweak).
var (
	cyberpunkLogs = []struct{ source, glob string }{
		{"cet", "bin/x64/plugins/cyber_engine_tweaks/scripting.log"},
		{"cet", "bin/x64/plugins/cyber_engine_tweaks/mods/*/*.log"},
		{"redscript", "r6/logs/redscript_rCURRENT.log"},
		{"red4ext", "red4ext/logs/red4ext*.log"},
		{"red4ext", "red4ext/plugins/*/*.log"},
	}
	cyberpunkPath = regexp.MustCompile(`(?i)(archive[\\/]pc[\\/]mod|r6[\\/]scripts|r6[\\/]tweaks|red4ext[\\/]plugins|bin[\\/]x64[\\/]plugins[\\/]cyber_engine_tweaks[\\/]mods)[\\/][^\s:'"()\[\]]+`)
	logLevel      = regexp.MustCompile(`(?i)\b(error|warn(?:ing)?|critical|fatal)\b`)
)

// ReadCyberpunkLogs adds warning and error lines that name a mod file from
// the framework logs written during the crashed session (modified within 12
// hours before the crash and no later than 10 minutes after it).
func (r *Report) ReadCyberpunkLogs(gameDir string) {
	if gameDir == "" {
		return
	}
	for _, l := range cyberpunkLogs {
		files, _ := filepath.Glob(filepath.Join(gameDir, filepath.FromSlash(l.glob)))
		sort.Strings(files)
		for _, file := range files {
			info, err := os.Stat(file)
			if err != nil || info.Size() > 64<<20 || !r.Time.IsZero() && (info.ModTime().Before(r.Time.Add(-12*time.Hour)) || info.ModTime().After(r.Time.Add(10*time.Minute))) {
				continue
			}
			text, err := os.ReadFile(file)
			if err != nil {
				continue
			}
			// A mod's own CET log names its folder by where it lives
			rel, _ := filepath.Rel(gameDir, filepath.Dir(file))
			own := filepath.ToSlash(rel)
			if !strings.Contains(own, "cyber_engine_tweaks/mods/") && !strings.Contains(own, "red4ext/plugins/") {
				own = ""
			}
			r.addLogLines(l.source, string(text), own)
		}
	}
}

// ReadPapyrusLog adds Papyrus warnings and errors from Skyrim/Fallout 4's
// script log (only written when the player turned Papyrus logging on).
func (r *Report) ReadPapyrusLog(path string) {
	info, err := os.Stat(path)
	if err != nil || info.Size() > 64<<20 || !r.Time.IsZero() && (info.ModTime().Before(r.Time.Add(-12*time.Hour)) || info.ModTime().After(r.Time.Add(10*time.Minute))) {
		return
	}
	text, err := os.ReadFile(path)
	if err != nil {
		return
	}
	r.addLogLines("papyrus", string(text), "")
}

const maxLogLines = 400

func (r *Report) addLogLines(source, text, own string) {
	lines := strings.Split(text, "\n")
	for i, line := range lines {
		line = strings.TrimSpace(strings.TrimRight(line, "\r"))
		if line == "" {
			continue
		}
		level := ""
		if m := logLevel.FindStringSubmatch(line); m != nil {
			level = strings.ToLower(m[1])
			if strings.HasPrefix(level, "warn") {
				level = "warning"
			} else {
				level = "error"
			}
		}
		if level == "" && own == "" {
			continue
		}
		path := own
		if m := cyberpunkPath.FindString(line); m != "" {
			path = strings.ReplaceAll(m, "\\", "/")
		}
		// Papyrus errors name scripts in the stack lines that follow them
		if source == "papyrus" {
			path = papyrusScripts(lines, i)
			if level == "" || path == "" {
				continue
			}
		}
		if path == "" {
			continue
		}
		if level == "" {
			level = "info"
		}
		r.Log = append(r.Log, LogLine{Source: source, Level: level, Text: line, Path: path})
		if len(r.Log) > maxLogLines {
			r.Log = r.Log[len(r.Log)-maxLogLines:]
		}
	}
}

var papyrusScript = regexp.MustCompile(`\]\.([A-Za-z0-9_]+)\.[A-Za-z0-9_]+\(\)|"([A-Za-z0-9_]+)\.psc"`)

// papyrusScripts is the script names in an error's stack ("\t[...].MyScript.OnUpdate() - "MyScript.psc" Line 12"),
// space-separated, for the error line at i.
func papyrusScripts(lines []string, i int) string {
	var names []string
	add := func(s string) {
		for _, n := range names {
			if n == s {
				return
			}
		}
		names = append(names, s)
	}
	for j := i; j < len(lines) && j < i+12; j++ {
		if j > i && strings.HasPrefix(strings.TrimSpace(lines[j]), "[") && !strings.HasPrefix(lines[j], "\t") {
			break
		}
		for _, m := range papyrusScript.FindAllStringSubmatch(lines[j], -1) {
			if m[1] != "" {
				add(m[1])
			} else {
				add(m[2])
			}
		}
	}
	if len(names) == 0 {
		return ""
	}
	return "papyrus:" + strings.Join(names, " ")
}
