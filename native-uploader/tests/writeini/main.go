// writeini writes the RainbowAnalytics.ini the mod ships (app.DefaultINI, CRLF for Notepad).
package main

import (
	"os"
	"strings"

	"github.com/ChromaGolem/rainbow-mods/native-uploader/internal/app"
)

func main() {
	os.WriteFile(os.Args[1], []byte(strings.ReplaceAll(app.DefaultINI, "\n", "\r\n")), 0o644)
}
