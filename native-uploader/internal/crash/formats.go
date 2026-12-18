package crash

import (
	"os"
	"time"
)

// Crash file formats, one per crash logger family.
const (
	// Crash Logger SSE/AE/VR, Buffout 4 / NG, Trainwreck (Skyrim SE, Fallout 4, Starfield)
	FormatCrashLogger = "crashlogger"
	// Cobb's Crash Logger and its forks: Yvile's Crash Logger (New Vegas), FO3 Crash Logger,
	// Crash Logger Improved (Oblivion)
	FormatCobb = "cobb"
	// Crash Log (kGnome) for Skyrim LE
	FormatSkyrimLE = "skyrimle"
	// Cyberpunk 2077's REDengine crash report folders
	FormatREDengine = "redengine"
	// Unreal Engine crash report folders (Oblivion Remastered)
	FormatUnrealDump = "unreal"
)

// Parse reads one crash file (or crash report folder) of the given format.
// game is the game key the file was found for; formats whose files don't
// name the game use it.
func Parse(format, game, path string) (*Report, error) {
	switch format {
	case FormatREDengine:
		return ParseREDReport(path)
	case FormatUnrealDump:
		return ParseUnrealReport(path, game)
	}
	raw, err := os.ReadFile(path)
	if err != nil {
		return nil, err
	}
	var r *Report
	switch format {
	case FormatCobb:
		r, err = ParseCobbLog(path, raw, game)
	case FormatSkyrimLE:
		r, err = ParseSkyrimLELog(path, raw)
	default:
		r, err = ParseCrashLog(path, raw)
	}
	if err != nil {
		return nil, err
	}
	if r.Time.IsZero() {
		if info, err := os.Stat(path); err == nil {
			r.Time = info.ModTime()
		}
	}
	return r, nil
}

// fileModTime is a file's modification time, or the zero time.
func fileModTime(path string) time.Time {
	if info, err := os.Stat(path); err == nil {
		return info.ModTime()
	}
	return time.Time{}
}
