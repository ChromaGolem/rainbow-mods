//go:build windows

package app

import (
	"strings"
	"unsafe"

	"golang.org/x/sys/windows"
)

// Running says whether any process with one of these executable names is running.
func Running(exes []string) bool {
	snap, err := windows.CreateToolhelp32Snapshot(windows.TH32CS_SNAPPROCESS, 0)
	if err != nil {
		return false
	}
	defer windows.CloseHandle(snap)
	var e windows.ProcessEntry32
	e.Size = uint32(unsafe.Sizeof(e))
	for err = windows.Process32First(snap, &e); err == nil; err = windows.Process32Next(snap, &e) {
		name := windows.UTF16ToString(e.ExeFile[:])
		for _, exe := range exes {
			if strings.EqualFold(name, exe) {
				return true
			}
		}
	}
	return false
}

// WaitForExit waits for a process to end and returns its exit code. ok is
// false when the process can't be watched (already gone).
func WaitForExit(pid int) (code uint32, ok bool) {
	h, err := windows.OpenProcess(windows.SYNCHRONIZE|windows.PROCESS_QUERY_LIMITED_INFORMATION, false, uint32(pid))
	if err != nil {
		return 0, false
	}
	defer windows.CloseHandle(h)
	if _, err := windows.WaitForSingleObject(h, windows.INFINITE); err != nil {
		return 0, false
	}
	if err := windows.GetExitCodeProcess(h, &code); err != nil {
		return 0, false
	}
	return code, true
}
