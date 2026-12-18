// Package mods reads the small registration files mod authors ship to opt
// their mod in, and decides which registered mods a crash belongs to.
//
// A mod opts in by shipping one JSON file in a Rainbow folder: Data\Rainbow\
// for Skyrim and Fallout 4 (so mod managers deploy it like any other file),
// or Rainbow\ in the game folder for Cyberpunk 2077:
//
//	{
//	  "rainbow": 1,
//	  "id": "my-cool-mod",
//	  "name": "My Cool Mod",
//	  "version": "1.2.0",
//	  "key": "rbm_0123456789abcdef0123456789abcdef",
//	  "games": ["skyrimse", "skyrimvr"],
//	  "dlls": ["MyCoolMod.dll"],
//	  "plugins": ["MyCoolMod.esp"],
//	  "scripts": ["MCM_MyCoolMod*"],
//	  "paths": ["red4ext/plugins/MyCoolMod/", "r6/scripts/MyCoolMod/"]
//	}
//
// A mod without a registration file is never reported to, and nothing about
// a crash is sent unless a registered mod's own code or records were part of it.
package mods

import (
	"encoding/json"
	"errors"
	"fmt"
	"os"
	"path"
	"path/filepath"
	"regexp"
	"sort"
	"strings"
)

// Registration is one mod's opt-in file.
type Registration struct {
	Format  int      `json:"rainbow"`
	ID      string   `json:"id"`
	Name    string   `json:"name"`
	Version string   `json:"version"`
	Key     string   `json:"key"`
	Games   []string `json:"games,omitempty"`
	DLLs    []string `json:"dlls,omitempty"`
	Plugins []string `json:"plugins,omitempty"`
	Scripts []string `json:"scripts,omitempty"`
	Paths   []string `json:"paths,omitempty"`

	File string `json:"-"` // where it was found
}

var (
	modKey = regexp.MustCompile(`^rbm_[0-9a-f]{32}$`)
	modID  = regexp.MustCompile(`^[A-Za-z0-9][A-Za-z0-9 ._\-]{0,127}$`)
)

// Validate explains what's wrong with a registration, for authors checking their file.
func (r *Registration) Validate() error {
	var problems []string
	if r.Format != 1 {
		problems = append(problems, `"rainbow" must be 1`)
	}
	if !modID.MatchString(r.ID) {
		problems = append(problems, `"id" must be 1-128 letters, digits, spaces, dots, dashes or underscores`)
	}
	if !modKey.MatchString(r.Key) {
		problems = append(problems, `"key" must be the mod key from the mod's settings in Rainbow (rbm_ and 32 hex characters)`)
	}
	if len(r.Version) > 64 {
		problems = append(problems, `"version" is longer than 64 characters`)
	}
	if len(r.DLLs)+len(r.Plugins)+len(r.Paths) == 0 {
		problems = append(problems, `list the mod's files in "dlls", "plugins" or "paths" so crashes can be matched to it`)
	}
	for _, p := range r.Paths {
		if strings.Contains(p, "..") || filepath.IsAbs(p) || strings.HasPrefix(p, "/") {
			problems = append(problems, fmt.Sprintf("path %q must be relative to the game folder", p))
		}
	}
	if len(problems) > 0 {
		return errors.New(strings.Join(problems, "; "))
	}
	return nil
}

// ForGame says whether the registration applies to a game key.
func (r *Registration) ForGame(game string) bool {
	if len(r.Games) == 0 {
		return true
	}
	for _, g := range r.Games {
		if strings.EqualFold(g, game) {
			return true
		}
	}
	return false
}

// DisplayName is the name, or the id.
func (r *Registration) DisplayName() string {
	if r.Name != "" {
		return r.Name
	}
	return r.ID
}

// Problem is a registration file that couldn't be used.
type Problem struct {
	File string
	Err  error
}

// Load reads every *.json in the given Rainbow folders. Files that don't
// parse or validate are returned as problems (shown to authors by the check
// command), never used. Duplicate ids keep the first file found.
func Load(dirs []string) ([]*Registration, []Problem) {
	var regs []*Registration
	var problems []Problem
	seen := map[string]bool{}
	for _, dir := range dirs {
		files, _ := filepath.Glob(filepath.Join(dir, "*.json"))
		sort.Strings(files)
		for _, file := range files {
			raw, err := os.ReadFile(file)
			if err != nil {
				problems = append(problems, Problem{file, err})
				continue
			}
			var r Registration
			if err := json.Unmarshal(raw, &r); err != nil {
				problems = append(problems, Problem{file, fmt.Errorf("not valid JSON: %w", err)})
				continue
			}
			if err := r.Validate(); err != nil {
				problems = append(problems, Problem{file, err})
				continue
			}
			if seen[strings.ToLower(r.ID)] {
				continue
			}
			seen[strings.ToLower(r.ID)] = true
			r.File = file
			regs = append(regs, &r)
		}
	}
	return regs, problems
}

// match is a case-insensitive glob match on a file name (Windows file names
// ignore case). A pattern without wildcards must match exactly.
func match(pattern, name string) bool {
	ok, err := path.Match(strings.ToLower(pattern), strings.ToLower(name))
	return err == nil && ok
}

// matchPath is a prefix match for folder patterns ("red4ext/plugins/MyMod/")
// and a glob match for the rest, on forward-slash paths relative to the game folder.
func matchPath(pattern, p string) bool {
	pattern = strings.ToLower(strings.ReplaceAll(pattern, "\\", "/"))
	p = strings.ToLower(strings.ReplaceAll(p, "\\", "/"))
	if strings.HasSuffix(pattern, "/") {
		return strings.HasPrefix(p+"/", pattern) || strings.HasPrefix(p, pattern)
	}
	if ok, err := path.Match(pattern, p); err == nil && ok {
		return true
	}
	return strings.HasPrefix(p, pattern+"/")
}
