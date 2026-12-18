//go:build windows

package app

import (
	"os"
	"path/filepath"

	"golang.org/x/sys/windows"
	"golang.org/x/sys/windows/registry"
)

// CurrentPlatform reads Windows' known folders and registry.
func CurrentPlatform() Platform {
	p := Platform{Registry: readRegistry}
	if dir, err := windows.KnownFolderPath(windows.FOLDERID_Documents, 0); err == nil {
		p.Documents = dir
	}
	if dir, err := windows.KnownFolderPath(windows.FOLDERID_LocalAppData, 0); err == nil {
		p.LocalAppData = dir
	} else {
		p.LocalAppData = os.Getenv("LOCALAPPDATA")
	}
	if dir := readKey(registry.CURRENT_USER, `Software\Valve\Steam`, "SteamPath"); dir != "" {
		p.SteamDir = filepath.FromSlash(dir)
	} else if dir := readRegistry(`SOFTWARE\WOW6432Node\Valve\Steam`, "InstallPath"); dir != "" {
		p.SteamDir = dir
	}
	return p
}

func readRegistry(key, value string) string {
	if v := readKey(registry.LOCAL_MACHINE, key, value); v != "" {
		return v
	}
	return readKey(registry.CURRENT_USER, key, value)
}

func readKey(root registry.Key, path, value string) string {
	k, err := registry.OpenKey(root, path, registry.QUERY_VALUE|registry.WOW64_64KEY)
	if err != nil {
		return ""
	}
	defer k.Close()
	v, _, err := k.GetStringValue(value)
	if err != nil {
		return ""
	}
	return v
}
