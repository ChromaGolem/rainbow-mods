// Package app is the reporter itself: finding games and their crash files,
// asking the player, remembering what was sent.
package app

import (
	"os"
	"path/filepath"
	"regexp"
	"strings"
)

// Game describes one supported game.
type Game struct {
	Key      string // crash.Report.Game
	Slug     string // host_game on events: a key of the server's config/mod_hosts.yml and /mods/<slug> (VR editions share it; custom_fields.game says which)
	Name     string
	Loader   string
	SteamIDs []string
	// Folder names under Documents\My Games (Skyrim, Fallout 4)
	MyGames []string
	// Crash Logger / Buffout 4 write here, under the My Games folder
	CrashSubdir string
	// Registry keys Bethesda's and GOG's installers write, value "Installed Path" or "path"
	RegistryKeys []string
	Exes         []string // the game's executables, to wait for in wrapper mode
	// Where registration files live, relative to the game folder
	RainbowDir string
}

// Games are the supported games, in the order they're shown.
var Games = []Game{
	{
		Key: "skyrimse", Slug: "skyrim", Name: "Skyrim Special Edition / Anniversary Edition", Loader: "skse",
		SteamIDs: []string{"489830"}, MyGames: []string{"Skyrim Special Edition", "Skyrim Special Edition GOG", "Skyrim Special Edition EPIC", "Skyrim Special Edition MS"},
		CrashSubdir:  "SKSE",
		RegistryKeys: []string{`SOFTWARE\WOW6432Node\Bethesda Softworks\Skyrim Special Edition`, `SOFTWARE\WOW6432Node\GOG.com\Games\1711230643`, `SOFTWARE\WOW6432Node\GOG.com\Games\1162721350`},
		Exes:         []string{"SkyrimSE.exe"}, RainbowDir: "Data/Rainbow",
	},
	{
		Key: "skyrimvr", Slug: "skyrim", Name: "Skyrim VR", Loader: "skse",
		SteamIDs: []string{"611670"}, MyGames: []string{"Skyrim VR"}, CrashSubdir: "SKSE",
		RegistryKeys: []string{`SOFTWARE\WOW6432Node\Bethesda Softworks\Skyrim VR`},
		Exes:         []string{"SkyrimVR.exe"}, RainbowDir: "Data/Rainbow",
	},
	{
		Key: "fallout4", Slug: "fallout-4", Name: "Fallout 4", Loader: "f4se",
		SteamIDs: []string{"377160"}, MyGames: []string{"Fallout4", "Fallout4 GOG", "Fallout4 EPIC", "Fallout4 MS"}, CrashSubdir: "F4SE",
		RegistryKeys: []string{`SOFTWARE\WOW6432Node\Bethesda Softworks\Fallout4`, `SOFTWARE\WOW6432Node\GOG.com\Games\1998527297`},
		Exes:         []string{"Fallout4.exe"}, RainbowDir: "Data/Rainbow",
	},
	{
		Key: "fallout4vr", Slug: "fallout-4", Name: "Fallout 4 VR", Loader: "f4se",
		SteamIDs: []string{"611660"}, MyGames: []string{"Fallout4VR"}, CrashSubdir: "F4SE",
		RegistryKeys: []string{`SOFTWARE\WOW6432Node\Bethesda Softworks\Fallout 4 VR`},
		Exes:         []string{"Fallout4VR.exe"}, RainbowDir: "Data/Rainbow",
	},
	{
		Key: "cyberpunk2077", Slug: "cyberpunk-2077", Name: "Cyberpunk 2077", Loader: "red4ext",
		SteamIDs:     []string{"1091500"},
		RegistryKeys: []string{`SOFTWARE\WOW6432Node\GOG.com\Games\1423049311`},
		Exes:         []string{"Cyberpunk2077.exe"}, RainbowDir: "Rainbow",
	},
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
// launched (SkyrimSE.exe, skse64_loader.exe, Cyberpunk2077.exe, ...).
func GameForExe(exe string) (Game, string, bool) {
	dir := filepath.Dir(exe)
	for i := 0; i < 4; i++ {
		for _, g := range Games {
			for _, name := range g.Exes {
				if fileExists(filepath.Join(dir, name)) {
					return g, dir, true
				}
			}
		}
		dir = filepath.Dir(dir)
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
