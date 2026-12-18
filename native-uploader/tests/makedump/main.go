// makedump writes a small Cyberpunk 2077 crash dump whose crash is inside
// the given RED4ext plugin DLL, for the end-to-end test:
//
//	go run ./tests/makedump <out.dmp> <plugin dll name>
package main

import (
	"fmt"
	"os"

	"github.com/ChromaGolem/rainbow-mods/native-uploader/internal/crash/crashtest"
)

func main() {
	if len(os.Args) != 3 {
		fmt.Fprintln(os.Stderr, "usage: makedump <out.dmp> <plugin.dll>")
		os.Exit(2)
	}
	dump := crashtest.Dump{
		Code:    0xC0000005,
		Address: 0x7FFA00011234,
		Modules: []crashtest.Module{
			{Path: `C:\Games\Cyberpunk 2077\bin\x64\Cyberpunk2077.exe`, Base: 0x7FF600000000, Size: 0x8000000, Version: [4]uint16{3, 0, 79, 11220}},
			{Path: `C:\Games\Cyberpunk 2077\red4ext\RED4ext.dll`, Base: 0x7FF900000000, Size: 0x100000, Version: [4]uint16{1, 27, 0, 0}},
			{Path: `C:\Games\Cyberpunk 2077\red4ext\plugins\` + os.Args[2], Base: 0x7FFA00000000, Size: 0x40000, Version: [4]uint16{0, 9, 2, 0}},
		},
		Stack: []uint64{0x7FFA00002000, 0x7FF600123456},
	}
	if err := os.WriteFile(os.Args[1], dump.Build(), 0o644); err != nil {
		fmt.Fprintln(os.Stderr, err)
		os.Exit(1)
	}
}
