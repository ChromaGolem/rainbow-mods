//go:build !windows

package app

import (
	"syscall"
	"time"
)

// Running isn't implemented off Windows: wrapper mode only waits for the
// process it started.
func Running([]string) bool { return false }

// WaitForExit polls until the process is gone. Off Windows the exit code
// isn't known, so it's reported as a crash (1) to look for crash files.
func WaitForExit(pid int) (uint32, bool) {
	if pid <= 0 || syscall.Kill(pid, 0) != nil {
		return 0, false
	}
	for syscall.Kill(pid, 0) == nil {
		time.Sleep(200 * time.Millisecond)
	}
	return 1, true
}
