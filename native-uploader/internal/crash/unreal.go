package crash

import (
	"crypto/sha256"
	"encoding/hex"
	"errors"
	"os"
	"path/filepath"
	"regexp"
	"strings"
)

// Unreal Engine's crash reporter leaves one folder per crash under
// Saved\Crashes (UECC-Windows-<guid>_0000): UEMinidump.dmp and
// CrashContext.runtime-xml. Oblivion Remastered runs Oblivion's Gamebryo code
// inside an Unreal Engine 5 front end, so its OBSE64 plugins crash into the
// same dump. Only module names and offsets are read from the dump; it stays
// on the player's machine.

// unrealGames says, per game key, which module is the game and which the script extender.
var unrealGames = map[string]struct{ exe, loaderPrefix, loader, pluginDir string }{
	"oblivionremastered": {"OblivionRemastered-Win64-Shipping.exe", "obse64_", "obse64", "/obse/plugins/"},
}

var ueErrorMessage = regexp.MustCompile(`(?s)<ErrorMessage>(.*?)</ErrorMessage>`)

// ParseUnrealReport reads one Unreal Engine crash folder for a game.
func ParseUnrealReport(folder, game string) (*Report, error) {
	spec, ok := unrealGames[game]
	if !ok {
		return nil, errors.New("not an Unreal Engine game: " + game)
	}
	dumps, _ := filepath.Glob(filepath.Join(folder, "*.dmp"))
	if len(dumps) == 0 {
		return nil, ErrNotACrashLog
	}
	raw, err := os.ReadFile(dumps[0])
	if err != nil {
		return nil, err
	}
	dump, err := ParseMinidump(raw)
	if err != nil {
		return nil, err
	}
	if _, ok := dump.Module(spec.exe); !ok {
		return nil, ErrNotACrashLog // another Unreal game's crash
	}
	sum := sha256.Sum256([]byte(filepath.Base(folder)))
	r := &Report{
		Game:        game,
		Loader:      spec.loader,
		Source:      "Unreal Engine crash dump",
		File:        folder,
		Fingerprint: hex.EncodeToString(sum[:8]),
		Exception:   ExceptionName(dump.ExceptionCode),
		Stack:       dump.Stack,
		Time:        fileModTime(dumps[0]),
	}
	if f, ok := dump.Locate(dump.ExceptionAddress); ok {
		r.Address = f
	}
	if m, ok := dump.Module(spec.exe); ok {
		r.GameVersion = m.Version
	}
	for _, m := range dump.Modules {
		name := strings.ToLower(m.Name())
		p := strings.ToLower(strings.ReplaceAll(m.Path, "\\", "/"))
		switch {
		case strings.HasPrefix(name, spec.loaderPrefix):
			r.LoaderVersion = m.Version
		case strings.Contains(p, spec.pluginDir):
			r.NativePlugins = append(r.NativePlugins, LoadedFile{Name: m.Name(), Version: m.Version})
		}
	}
	// The engine's assert or fatal error text, when it wrote one (not for plain access violations)
	if text, err := os.ReadFile(filepath.Join(folder, "CrashContext.runtime-xml")); err == nil {
		if m := ueErrorMessage.FindSubmatch(text); m != nil {
			msg := strings.TrimSpace(string(m[1]))
			if msg != "" && !strings.Contains(strings.ToLower(msg), "unhandled exception") {
				r.Exception = firstLine(msg)
			}
		}
	}
	return r, nil
}

func firstLine(s string) string {
	if i := strings.IndexAny(s, "\r\n"); i >= 0 {
		s = s[:i]
	}
	if len(s) > 200 {
		s = s[:200]
	}
	return s
}
