package crash

import (
	"bufio"
	"crypto/sha256"
	"encoding/hex"
	"path"
	"path/filepath"
	"regexp"
	"strconv"
	"strings"
	"time"
)

// Crash Log (kGnome's SKSE plugin for Skyrim LE) writes
// crash_YYYY_MM_DD_HH_MM_<n>.log next to TESV.exe:
//
//	Crash Log, version 4
//	Code: 0xc0000005.
//	Address: TESV.exe+0x0089b672.
//	Memory at <unknown>+0x00000028 could not be read.
//
//	Loaded modules:
//
//	BaseAddress EndAddress FileName
//	0x00400000 0x01e5e000 C:\Games\Skyrim\TESV.exe
//
//	Stack trace:
//
//	Frame: 0, FP: TESV.exe+0x0089b672
//	Param 0: MyMod.dll+0x00012345 (void*)
//	RET: TESV.exe+0x00442210
//
// Frame addresses are where each frame was executing (the call stack);
// parameters that point into a module are return-address candidates. The log
// has no load order or form information.

var (
	leHeader  = regexp.MustCompile(`^Crash Log, version (\d+)`)
	leCode    = regexp.MustCompile(`^Code: 0x([0-9A-Fa-f]{8})`)
	leAddress = regexp.MustCompile(`^Address: (.+?)\+0x([0-9A-Fa-f]+)`)
	leFrame   = regexp.MustCompile(`^Frame: \d+, FP: (.+?)\+0x([0-9A-Fa-f]+)`)
	leParam   = regexp.MustCompile(`^(?:Param \d+|RET): (.+?)\+0x([0-9A-Fa-f]+)`)
	leModule  = regexp.MustCompile(`^0x[0-9A-Fa-f]{8} 0x[0-9A-Fa-f]{8} (.+?)\s*$`)
	leName    = regexp.MustCompile(`crash_(\d{4})_(\d{2})_(\d{2})_(\d{2})_(\d{2})_`)
)

// ParseSkyrimLELog reads a Crash Log (Skyrim LE) file.
func ParseSkyrimLELog(file string, content []byte) (*Report, error) {
	sum := sha256.Sum256(content)
	r := &Report{File: file, Fingerprint: hex.EncodeToString(sum[:8]), Game: "skyrimle", Loader: "skse", GameVersion: "1.9.32.0"}
	scanner := bufio.NewScanner(strings.NewReader(string(content)))
	scanner.Buffer(make([]byte, 1024*1024), 1024*1024)
	header := false
	for scanner.Scan() {
		line := strings.TrimSpace(strings.TrimRight(scanner.Text(), "\r"))
		if line == "" {
			continue
		}
		if m := leHeader.FindStringSubmatch(line); m != nil {
			header = true
			r.Source = "Crash Log " + m[1]
			continue
		}
		if m := leCode.FindStringSubmatch(line); m != nil {
			code, _ := strconv.ParseUint(m[1], 16, 32)
			r.Exception = ExceptionName(uint32(code))
			continue
		}
		if m := leAddress.FindStringSubmatch(line); m != nil && known(m[1]) {
			r.Address = Frame{Module: m[1], Offset: hexNumber(m[2])}
			continue
		}
		if m := leFrame.FindStringSubmatch(line); m != nil {
			if known(m[1]) {
				r.CallStack = append(r.CallStack, Frame{Module: m[1], Offset: hexNumber(m[2])})
			}
			continue
		}
		if m := leParam.FindStringSubmatch(line); m != nil {
			if f := (Frame{Module: m[1], Offset: hexNumber(m[2])}); known(m[1]) && !containsFrame(r.Stack, f) {
				r.Stack = append(r.Stack, f)
			}
			continue
		}
		if m := leModule.FindStringSubmatch(line); m != nil {
			p := strings.ReplaceAll(m[1], "\\", "/")
			name := path.Base(p)
			if strings.Contains(strings.ToLower(p), "/skse/plugins/") {
				r.NativePlugins = append(r.NativePlugins, LoadedFile{Name: name})
			} else if strings.HasPrefix(strings.ToLower(name), "skse_1_") {
				r.LoaderVersion = strings.ReplaceAll(strings.TrimSuffix(strings.TrimPrefix(strings.ToLower(name), "skse_"), ".dll"), "_", ".")
			}
		}
	}
	if err := scanner.Err(); err != nil {
		return nil, err
	}
	if !header || r.Exception == "" {
		return nil, ErrNotACrashLog
	}
	if r.Address.Module == "" && len(r.CallStack) > 0 {
		r.Address = r.CallStack[0]
	}
	if m := leName.FindStringSubmatch(filepath.Base(file)); m != nil {
		n := make([]int, 5)
		for i := range n {
			n[i], _ = strconv.Atoi(m[i+1])
		}
		r.Time = time.Date(n[0], time.Month(n[1]), n[2], n[3], n[4], 0, 0, time.Local)
	}
	return r, nil
}

// known says whether a "pretty" address named a module ("<unknown>" doesn't).
func known(module string) bool {
	return module != "" && !strings.HasPrefix(module, "<") && !strings.HasPrefix(module, "0x")
}
