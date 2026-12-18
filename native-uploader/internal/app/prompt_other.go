//go:build !windows

package app

// GUIAsker on other systems declines: there's no dialog to show.
func GUIAsker() Asker { return NoAsker{} }
