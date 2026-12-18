package app

import (
	"os"
	"path/filepath"
	"regexp"
	"sort"
	"strings"
)

// Install is one game found on this PC, with where its crash files and its
// mods' registration files are.
type Install struct {
	Game        Game
	Dir         string     // the game folder ("" when only its crash folder was found)
	CrashDirs   []CrashDir // folders that receive crash logs or crash report folders
	PapyrusLog  string     // Skyrim/Fallout 4/Starfield script log, used for breadcrumbs when the player turned it on
	RainbowDirs []string   // game folder's Rainbow folder plus each Mod Organizer 2 mod's
}

// CrashDir is one folder to look in for crashes.
type CrashDir struct {
	Path string
	CrashSource
}

// Platform is what the operating system tells us about folders.
type Platform struct {
	Documents    string                         // the player's Documents folder (OneDrive-aware on Windows)
	LocalAppData string                         // %LOCALAPPDATA%
	SteamDir     string                         // Steam's install folder
	Registry     func(key, value string) string // HKLM/HKCU string values ("" when absent)
}

// Overrides come from settings and flags, for games the reporter can't find.
type Overrides struct {
	GameDirs map[string]string // game key -> folder
	MO2      []string          // extra (portable) Mod Organizer 2 instance folders
}

// Discover finds the supported games on this PC.
func Discover(p Platform, o Overrides) []Install {
	var steamLibs []string
	if p.SteamDir != "" {
		steamLibs = append(steamLibs, p.SteamDir)
		if raw, err := os.ReadFile(filepath.Join(p.SteamDir, "steamapps", "libraryfolders.vdf")); err == nil {
			steamLibs = append(steamLibs, SteamLibraries(string(raw))...)
		}
	}
	instances := mo2Instances(p, o)

	var out []Install
	for _, g := range Games {
		in := Install{Game: g, Dir: o.GameDirs[g.Key]}
		if in.Dir == "" && p.Registry != nil {
			for _, key := range g.RegistryKeys {
				for _, value := range []string{"Installed Path", "path"} {
					if dir := p.Registry(key, value); dir != "" && dirExists(dir) {
						in.Dir = dir
						break
					}
				}
				if in.Dir != "" {
					break
				}
			}
		}
		for _, id := range g.SteamIDs {
			if in.Dir == "" {
				in.Dir = steamGameDir(steamLibs, id)
			}
		}

		// Crash folders outside the game folder count as found only when they exist; the game
		// folder's are filled in once the game folder is known (below)
		for _, folder := range g.MyGames {
			base := filepath.Join(p.Documents, "My Games", folder)
			if p.Documents == "" || !dirExists(base) {
				continue
			}
			for _, c := range g.Crash {
				if c.Base == "mygames" {
					in.CrashDirs = append(in.CrashDirs, CrashDir{filepath.Join(base, filepath.FromSlash(c.Dir)), c})
				}
			}
			if g.Papyrus && in.PapyrusLog == "" {
				in.PapyrusLog = filepath.Join(base, "Logs", "Script", "Papyrus.0.log")
			}
		}
		for _, c := range g.Crash {
			if c.Base == "localappdata" && p.LocalAppData != "" {
				if d := filepath.Join(p.LocalAppData, filepath.FromSlash(c.Dir)); dirExists(d) || in.Dir != "" {
					in.CrashDirs = append(in.CrashDirs, CrashDir{d, c})
				}
			}
		}
		if in.Dir == "" && len(in.CrashDirs) == 0 {
			continue
		}
		if in.Dir != "" {
			in.RainbowDirs = append(in.RainbowDirs, filepath.Join(in.Dir, filepath.FromSlash(g.RainbowDir)))
		}
		for _, inst := range instances {
			if inst.matches(g, in.Dir) {
				in.RainbowDirs = append(in.RainbowDirs, inst.rainbowDirs()...)
				if in.Dir == "" && inst.gamePath != "" && dirExists(inst.gamePath) {
					in.Dir = inst.gamePath
					in.RainbowDirs = append([]string{filepath.Join(in.Dir, filepath.FromSlash(g.RainbowDir))}, in.RainbowDirs...)
				}
			}
		}
		if in.Dir != "" {
			for _, c := range g.Crash {
				if c.Base == "game" {
					in.CrashDirs = append(in.CrashDirs, CrashDir{filepath.Join(in.Dir, filepath.FromSlash(c.Dir)), c})
				}
			}
		}
		out = append(out, in)
	}
	return out
}

// mo2Instance is a Mod Organizer 2 instance. MO2 keeps mods out of the game
// folder (it shows them to the game through a virtual file system), so their
// registration files are read from its mods folder directly.
type mo2Instance struct {
	dir, gameName, gamePath, modsDir string
}

var (
	iniGameName = regexp.MustCompile(`(?m)^gameName=(.*?)\s*$`)
	iniGamePath = regexp.MustCompile(`(?m)^gamePath=(?:@ByteArray\()?(.*?)\)?\s*$`)
	iniBaseDir  = regexp.MustCompile(`(?m)^base_directory=(.*?)\s*$`)
	iniModDir   = regexp.MustCompile(`(?m)^mod_directory=(.*?)\s*$`)
)

func mo2Instances(p Platform, o Overrides) []mo2Instance {
	var dirs []string
	if p.LocalAppData != "" {
		found, _ := filepath.Glob(filepath.Join(p.LocalAppData, "ModOrganizer", "*", "ModOrganizer.ini"))
		sort.Strings(found)
		for _, f := range found {
			dirs = append(dirs, filepath.Dir(f))
		}
	}
	dirs = append(dirs, o.MO2...)

	var out []mo2Instance
	for _, dir := range dirs {
		raw, err := os.ReadFile(filepath.Join(dir, "ModOrganizer.ini"))
		if err != nil {
			continue
		}
		ini := string(raw)
		inst := mo2Instance{dir: dir}
		if m := iniGameName.FindStringSubmatch(ini); m != nil {
			inst.gameName = m[1]
		}
		if m := iniGamePath.FindStringSubmatch(ini); m != nil {
			inst.gamePath = iniPath(m[1])
		}
		base := dir
		if m := iniBaseDir.FindStringSubmatch(ini); m != nil && m[1] != "" {
			base = iniPath(m[1])
		}
		inst.modsDir = filepath.Join(base, "mods")
		if m := iniModDir.FindStringSubmatch(ini); m != nil && m[1] != "" {
			inst.modsDir = iniPath(strings.ReplaceAll(m[1], "%BASE_DIR%", base))
		}
		out = append(out, inst)
	}
	return out
}

// MO2 writes paths with doubled backslashes or forward slashes
func iniPath(s string) string {
	s = strings.Trim(strings.ReplaceAll(s, `\\`, `\`), `"`)
	return filepath.FromSlash(strings.ReplaceAll(s, `\`, "/"))
}

func (i mo2Instance) matches(g Game, gameDir string) bool {
	if gameDir != "" && i.gamePath != "" {
		return strings.EqualFold(filepath.Clean(gameDir), filepath.Clean(i.gamePath))
	}
	name := strings.ToLower(i.gameName)
	for _, n := range g.MO2Names {
		if name == n || g.Key == "cyberpunk2077" && strings.HasPrefix(name, n) {
			return true
		}
	}
	return false
}

// Each MO2 mod folder mirrors Data\ (Bethesda games) or the game folder
// (Cyberpunk), so a mod's registration is at mods\<mod>\Rainbow either way.
func (i mo2Instance) rainbowDirs() []string {
	found, _ := filepath.Glob(filepath.Join(i.modsDir, "*", "Rainbow"))
	sort.Strings(found)
	return found
}
