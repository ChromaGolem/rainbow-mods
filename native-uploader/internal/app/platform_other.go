//go:build !windows

package app

import "os"

// CurrentPlatform on other systems reads environment variables, so the
// reporter can be tested (and used under Proton/Wine with the folders given
// explicitly): RAINBOW_DOCUMENTS, LOCALAPPDATA, RAINBOW_STEAM_DIR.
func CurrentPlatform() Platform {
	return Platform{
		Documents:    os.Getenv("RAINBOW_DOCUMENTS"),
		LocalAppData: os.Getenv("LOCALAPPDATA"),
		SteamDir:     os.Getenv("RAINBOW_STEAM_DIR"),
	}
}
