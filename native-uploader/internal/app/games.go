// Package app is the reporter itself: finding games and their crash files,
// asking the player, remembering what was sent.
package app

import (
	"os"
	"path/filepath"
	"regexp"
	"strings"

	"github.com/ChromaGolem/rainbow-mods/native-uploader/internal/crash"
)

// CrashSource is a folder where a game's crash logger (or the game itself)
// leaves crash files.
type CrashSource struct {
	Base    string // "mygames" (Documents\My Games\<MyGames>), "game" (the game folder), "localappdata"
	Dir     string // under Base, forward slashes
	Pattern string // file (or folder) name glob, case-insensitive
	Folders bool   // each crash is a folder (REDengine, Unreal Engine), not a file
}

// Fixed says whether the crash logger rewrites one file every session
// (CrashLogger.log), so its name alone doesn't identify a crash.
func (c CrashSource) Fixed() bool { return !strings.ContainsAny(c.Pattern, "*?[") }

// Game describes one supported game (edition).
type Game struct {
	Key      string // crash.Report.Game
	Slug     string // host_game on events: a key of the server's config/mod_hosts.yml and /mods/<slug> (editions share it; custom_fields.game says which)
	Name     string
	Loader   string
	Format   string // crash.Format*: how its crash files are read
	SteamIDs []string
	// Folder names under Documents\My Games
	MyGames []string
	Crash   []CrashSource
	// Papyrus writes Logs\Script\Papyrus.0.log under the My Games folder (Skyrim, Fallout 4, Starfield)
	Papyrus bool
	// Registry keys Bethesda's and GOG's installers write, value "Installed Path" or "path"
	RegistryKeys []string
	Exes         []string // the game's executables, to wait for in wrapper mode
	ExeDir       string   // where they are under the game folder, when not at its top ("bin/x64")
	// Where registration files live, relative to the game folder
	RainbowDir string
	// Mod Organizer 2's gameName for it, lowercase
	MO2Names []string
}

// Games are the supported games, in the order they're shown.
var Games = []Game{
	{
		Key: "skyrimse", Slug: "skyrim", Name: "Skyrim Special Edition / Anniversary Edition", Loader: "skse", Format: crash.FormatCrashLogger,
		SteamIDs: []string{"489830"}, MyGames: []string{"Skyrim Special Edition", "Skyrim Special Edition GOG", "Skyrim Special Edition EPIC", "Skyrim Special Edition MS"},
		Crash:        []CrashSource{{Base: "mygames", Dir: "SKSE", Pattern: "crash-*.log"}},
		Papyrus:      true,
		RegistryKeys: []string{`SOFTWARE\WOW6432Node\Bethesda Softworks\Skyrim Special Edition`, `SOFTWARE\WOW6432Node\GOG.com\Games\1711230643`, `SOFTWARE\WOW6432Node\GOG.com\Games\1162721350`},
		Exes:         []string{"SkyrimSE.exe"}, RainbowDir: "Data/Rainbow", MO2Names: []string{"skyrim special edition"},
	},
	{
		Key: "skyrimvr", Slug: "skyrim", Name: "Skyrim VR", Loader: "skse", Format: crash.FormatCrashLogger,
		SteamIDs: []string{"611670"}, MyGames: []string{"Skyrim VR"},
		Crash:        []CrashSource{{Base: "mygames", Dir: "SKSE", Pattern: "crash-*.log"}},
		Papyrus:      true,
		RegistryKeys: []string{`SOFTWARE\WOW6432Node\Bethesda Softworks\Skyrim VR`},
		Exes:         []string{"SkyrimVR.exe"}, RainbowDir: "Data/Rainbow", MO2Names: []string{"skyrim vr"},
	},
	{
		// Skyrim (2011, "Legendary Edition"): 32-bit, SKSE 1.7.3. Crash Log (kGnome) writes
		// crash_<date>_<n>.log next to TESV.exe.
		Key: "skyrimle", Slug: "skyrim", Name: "Skyrim Legendary Edition", Loader: "skse", Format: crash.FormatSkyrimLE,
		SteamIDs: []string{"72850"}, MyGames: []string{"Skyrim"},
		Crash:        []CrashSource{{Base: "game", Pattern: "crash_*.log"}},
		Papyrus:      true,
		RegistryKeys: []string{`SOFTWARE\WOW6432Node\Bethesda Softworks\Skyrim`},
		Exes:         []string{"TESV.exe"}, RainbowDir: "Data/Rainbow", MO2Names: []string{"skyrim"},
	},
	{
		Key: "fallout4", Slug: "fallout-4", Name: "Fallout 4", Loader: "f4se", Format: crash.FormatCrashLogger,
		SteamIDs: []string{"377160"}, MyGames: []string{"Fallout4", "Fallout4 GOG", "Fallout4 EPIC", "Fallout4 MS"},
		Crash:        []CrashSource{{Base: "mygames", Dir: "F4SE", Pattern: "crash-*.log"}},
		Papyrus:      true,
		RegistryKeys: []string{`SOFTWARE\WOW6432Node\Bethesda Softworks\Fallout4`, `SOFTWARE\WOW6432Node\GOG.com\Games\1998527297`},
		Exes:         []string{"Fallout4.exe"}, RainbowDir: "Data/Rainbow", MO2Names: []string{"fallout 4"},
	},
	{
		Key: "fallout4vr", Slug: "fallout-4", Name: "Fallout 4 VR", Loader: "f4se", Format: crash.FormatCrashLogger,
		SteamIDs: []string{"611660"}, MyGames: []string{"Fallout4VR"},
		Crash:        []CrashSource{{Base: "mygames", Dir: "F4SE", Pattern: "crash-*.log"}},
		Papyrus:      true,
		RegistryKeys: []string{`SOFTWARE\WOW6432Node\Bethesda Softworks\Fallout 4 VR`},
		Exes:         []string{"Fallout4VR.exe"}, RainbowDir: "Data/Rainbow", MO2Names: []string{"fallout 4 vr"},
	},
	{
		// Trainwreck writes <date>.log under My Games\Starfield\SFSE\Crashlogs
		Key: "starfield", Slug: "starfield", Name: "Starfield", Loader: "sfse", Format: crash.FormatCrashLogger,
		SteamIDs: []string{"1716740"}, MyGames: []string{"Starfield"},
		Crash:   []CrashSource{{Base: "mygames", Dir: "SFSE/Crashlogs", Pattern: "*.log"}},
		Papyrus: true,
		Exes:    []string{"Starfield.exe"}, RainbowDir: "Data/Rainbow", MO2Names: []string{"starfield"},
	},
	{
		// Yvile's Crash Logger writes CrashLogger.log next to FalloutNV.exe and keeps
		// earlier ones in "Crash Logs"; the same log is read once (by content)
		Key: "falloutnv", Slug: "fallout-new-vegas", Name: "Fallout: New Vegas", Loader: "nvse", Format: crash.FormatCobb,
		SteamIDs: []string{"22380", "22490"}, MyGames: []string{"FalloutNV"},
		Crash:        []CrashSource{{Base: "game", Pattern: "CrashLogger.log"}, {Base: "game", Dir: "Crash Logs", Pattern: "*.log"}},
		RegistryKeys: []string{`SOFTWARE\WOW6432Node\Bethesda Softworks\FalloutNV`, `SOFTWARE\WOW6432Node\GOG.com\Games\1454587428`},
		Exes:         []string{"FalloutNV.exe"}, RainbowDir: "Data/Rainbow", MO2Names: []string{"new vegas", "fallout new vegas", "ttw"},
	},
	{
		// FO3 Crash Logger (a fork of Yvile's): CrashLogger.log, Crash Logs, or Data\FOSE\Plugins\Crash Logs
		Key: "fallout3", Slug: "fallout-3", Name: "Fallout 3", Loader: "fose", Format: crash.FormatCobb,
		SteamIDs: []string{"22370", "22300"}, MyGames: []string{"Fallout3"},
		Crash: []CrashSource{
			{Base: "game", Pattern: "CrashLogger.log"}, {Base: "game", Dir: "Crash Logs", Pattern: "*.log"},
			{Base: "game", Dir: "Data/FOSE/Plugins/Crash Logs", Pattern: "*.log"},
		},
		RegistryKeys: []string{`SOFTWARE\WOW6432Node\Bethesda Softworks\Fallout3`, `SOFTWARE\WOW6432Node\GOG.com\Games\1454315831`},
		Exes:         []string{"Fallout3.exe"}, RainbowDir: "Data/Rainbow", MO2Names: []string{"fallout 3"},
	},
	{
		// Crash Logger Improved (xOBSE fork of Yvile's): CrashLogger.log next to Oblivion.exe, and "Crash Logs"
		Key: "oblivion", Slug: "oblivion", Name: "Oblivion", Loader: "obse", Format: crash.FormatCobb,
		SteamIDs: []string{"22330"}, MyGames: []string{"Oblivion"},
		Crash:        []CrashSource{{Base: "game", Pattern: "CrashLogger.log"}, {Base: "game", Dir: "Crash Logs", Pattern: "*.log"}},
		RegistryKeys: []string{`SOFTWARE\WOW6432Node\Bethesda Softworks\Oblivion`, `SOFTWARE\WOW6432Node\GOG.com\Games\1458058109`},
		Exes:         []string{"Oblivion.exe"}, RainbowDir: "Data/Rainbow", MO2Names: []string{"oblivion"},
	},
	{
		// Unreal Engine 5 front end: its crash reporter leaves a folder per crash under Saved\Crashes
		// holding a minidump. Which of the two Saved folders it uses is checked both ways.
		Key: "oblivionremastered", Slug: "oblivion", Name: "Oblivion Remastered", Loader: "obse64", Format: crash.FormatUnrealDump,
		SteamIDs: []string{"2623190"}, MyGames: []string{"Oblivion Remastered"},
		Crash: []CrashSource{
			{Base: "mygames", Dir: "Saved/Crashes", Pattern: "*", Folders: true},
			{Base: "localappdata", Dir: "OblivionRemastered/Saved/Crashes", Pattern: "*", Folders: true},
		},
		Exes: []string{"OblivionRemastered-Win64-Shipping.exe"}, ExeDir: "OblivionRemastered/Binaries/Win64",
		RainbowDir: "OblivionRemastered/Content/Dev/ObvData/Data/Rainbow", MO2Names: []string{"oblivion remastered"},
	},
	{
		Key: "cyberpunk2077", Slug: "cyberpunk-2077", Name: "Cyberpunk 2077", Loader: "red4ext", Format: crash.FormatREDengine,
		SteamIDs:     []string{"1091500"},
		Crash:        []CrashSource{{Base: "localappdata", Dir: "REDEngine/ReportQueue", Pattern: "cyberpunk2077*", Folders: true}},
		RegistryKeys: []string{`SOFTWARE\WOW6432Node\GOG.com\Games\1423049311`},
		Exes:         []string{"Cyberpunk2077.exe"}, ExeDir: "bin/x64", RainbowDir: "Rainbow", MO2Names: []string{"cyberpunk 2077"},
	},
}

// GameKeys lists every game key, for help text.
func GameKeys() string {
	keys := make([]string, len(Games))
	for i, g := range Games {
		keys[i] = g.Key
	}
	return strings.Join(keys, "|")
}

// GameByKey finds a game.
func GameByKey(key string) (Game, bool) {
	for _, g := range Games {
		if g.Key == key {
			return g, true
		}
	}
	return Game{}, false
}

// GameForExe finds the game whose folder holds an executable the player
// launched (SkyrimSE.exe, skse64_loader.exe, Cyberpunk2077.exe,
// OblivionRemastered-Win64-Shipping.exe, ...), and that folder.
func GameForExe(exe string) (Game, string, bool) {
	dir := filepath.Dir(exe)
	for i := 0; i < 5; i++ {
		for _, g := range Games {
			for _, name := range g.Exes {
				if fileExists(filepath.Join(dir, filepath.FromSlash(g.ExeDir), name)) {
					return g, dir, true
				}
			}
		}
		parent := filepath.Dir(dir)
		if parent == dir {
			break
		}
		dir = parent
	}
	return Game{}, "", false
}

var vdfPath = regexp.MustCompile(`"path"\s+"((?:[^"\\]|\\.)*)"`)

// SteamLibraries lists the library folders in a Steam libraryfolders.vdf.
func SteamLibraries(vdf string) []string {
	var out []string
	for _, m := range vdfPath.FindAllStringSubmatch(vdf, -1) {
		out = append(out, strings.ReplaceAll(m[1], `\\`, `\`))
	}
	return out
}

var acfInstallDir = regexp.MustCompile(`"installdir"\s+"((?:[^"\\]|\\.)*)"`)

// steamGameDir finds a Steam game's folder from its app manifest.
func steamGameDir(libraries []string, appID string) string {
	for _, lib := range libraries {
		apps := filepath.Join(lib, "steamapps")
		raw, err := os.ReadFile(filepath.Join(apps, "appmanifest_"+appID+".acf"))
		if err != nil {
			continue
		}
		if m := acfInstallDir.FindStringSubmatch(string(raw)); m != nil {
			dir := filepath.Join(apps, "common", strings.ReplaceAll(m[1], `\\`, `\`))
			if dirExists(dir) {
				return dir
			}
		}
	}
	return ""
}

func fileExists(p string) bool {
	info, err := os.Stat(p)
	return err == nil && !info.IsDir()
}

func dirExists(p string) bool {
	info, err := os.Stat(p)
	return err == nil && info.IsDir()
}
