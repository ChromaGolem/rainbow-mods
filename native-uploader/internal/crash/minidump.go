package crash

import (
	"encoding/binary"
	"errors"
	"fmt"
	"strings"
	"unicode/utf16"
)

// Minidump is the little the reporter needs from a Windows minidump: the
// exception, the loaded modules, and return addresses found on the crashing
// thread's stack. Only the dump's own tables are read; nothing is executed or
// symbolized, and the dump itself is never sent.
type Minidump struct {
	ExceptionCode    uint32
	ExceptionAddress uint64
	Modules          []DumpModule
	Stack            []Frame // return-address candidates, most recent first
}

// DumpModule is one loaded module.
type DumpModule struct {
	Path    string
	Base    uint64
	Size    uint64
	Version string // "3.0.79.11220" from the module's file version, when the dump has it
}

// Name is the module's file name.
func (m DumpModule) Name() string {
	p := strings.ReplaceAll(m.Path, "\\", "/")
	return p[strings.LastIndex(p, "/")+1:]
}

const (
	streamThreadList = 3
	streamModuleList = 4
	streamException  = 6
	maxModules       = 4096
	maxStackFrames   = 64
	contextRspOffset = 0x98 // x64 CONTEXT.Rsp
)

var errNotMinidump = errors.New("not a minidump")

// ParseMinidump reads a Windows x64 minidump.
func ParseMinidump(b []byte) (*Minidump, error) {
	le := binary.LittleEndian
	if len(b) < 32 || string(b[0:4]) != "MDMP" {
		return nil, errNotMinidump
	}
	count := int(le.Uint32(b[8:]))
	dirRva := int(le.Uint32(b[12:]))
	if count > 1024 || dirRva+count*12 > len(b) {
		return nil, errNotMinidump
	}
	type location struct{ size, rva int }
	streams := map[uint32]location{}
	for i := 0; i < count; i++ {
		o := dirRva + i*12
		streams[le.Uint32(b[o:])] = location{int(le.Uint32(b[o+4:])), int(le.Uint32(b[o+8:]))}
	}
	in := func(rva, size int) bool { return rva >= 0 && size >= 0 && rva+size <= len(b) }

	d := &Minidump{}
	ex, ok := streams[streamException]
	if !ok || !in(ex.rva, 168) {
		return nil, errors.New("the dump has no exception")
	}
	threadID := le.Uint32(b[ex.rva:])
	d.ExceptionCode = le.Uint32(b[ex.rva+8:])
	d.ExceptionAddress = le.Uint64(b[ex.rva+24:])
	ctxSize, ctxRva := int(le.Uint32(b[ex.rva+160:])), int(le.Uint32(b[ex.rva+164:]))

	if ml, ok := streams[streamModuleList]; ok && in(ml.rva, 4) {
		n := int(le.Uint32(b[ml.rva:]))
		for i := 0; i < n && i < maxModules; i++ {
			o := ml.rva + 4 + i*108
			if !in(o, 108) {
				break
			}
			m := DumpModule{Base: le.Uint64(b[o:]), Size: uint64(le.Uint32(b[o+8:]))}
			m.Path = readMinidumpString(b, int(le.Uint32(b[o+20:])))
			// VS_FIXEDFILEINFO starts at o+24: signature, struct version, file version MS, LS
			if le.Uint32(b[o+24:]) == 0xFEEF04BD {
				ms, ls := le.Uint32(b[o+32:]), le.Uint32(b[o+36:])
				m.Version = fmt.Sprintf("%d.%d.%d.%d", ms>>16, ms&0xFFFF, ls>>16, ls&0xFFFF)
			}
			d.Modules = append(d.Modules, m)
		}
	}

	// The crashing thread's stack, from its saved RSP up
	if tl, ok := streams[streamThreadList]; ok && in(tl.rva, 4) && in(ctxRva, contextRspOffset+8) && ctxSize >= contextRspOffset+8 {
		rsp := le.Uint64(b[ctxRva+contextRspOffset:])
		n := int(le.Uint32(b[tl.rva:]))
		for i := 0; i < n && i < 10000; i++ {
			o := tl.rva + 4 + i*48
			if !in(o, 48) {
				break
			}
			if le.Uint32(b[o:]) != threadID {
				continue
			}
			start := le.Uint64(b[o+24:])
			size, rva := int(le.Uint32(b[o+32:])), int(le.Uint32(b[o+36:]))
			if !in(rva, size) || rsp < start || rsp >= start+uint64(size) {
				break
			}
			for p := rva + int(rsp-start)&^7; p+8 <= rva+size && len(d.Stack) < maxStackFrames; p += 8 {
				if f, ok := d.Locate(le.Uint64(b[p:])); ok {
					d.Stack = append(d.Stack, f)
				}
			}
			break
		}
	}
	return d, nil
}

// Locate names the module an address falls in.
func (d *Minidump) Locate(addr uint64) (Frame, bool) {
	for _, m := range d.Modules {
		if addr >= m.Base && addr < m.Base+m.Size {
			return Frame{Module: m.Name(), Offset: addr - m.Base}, true
		}
	}
	return Frame{}, false
}

// Module finds a loaded module by file name.
func (d *Minidump) Module(name string) (DumpModule, bool) {
	for _, m := range d.Modules {
		if strings.EqualFold(m.Name(), name) {
			return m, true
		}
	}
	return DumpModule{}, false
}

func readMinidumpString(b []byte, rva int) string {
	if rva < 0 || rva+4 > len(b) {
		return ""
	}
	n := int(binary.LittleEndian.Uint32(b[rva:]))
	if n > 4096 || rva+4+n > len(b) {
		return ""
	}
	u := make([]uint16, n/2)
	for i := range u {
		u[i] = binary.LittleEndian.Uint16(b[rva+4+i*2:])
	}
	return string(utf16.Decode(u))
}

// ExceptionName is the usual name for a Windows exception code.
func ExceptionName(code uint32) string {
	switch code {
	case 0xC0000005:
		return "EXCEPTION_ACCESS_VIOLATION"
	case 0xC0000409:
		return "STATUS_STACK_BUFFER_OVERRUN"
	case 0xC00000FD:
		return "EXCEPTION_STACK_OVERFLOW"
	case 0xC0000374:
		return "STATUS_HEAP_CORRUPTION"
	case 0xC000001D:
		return "EXCEPTION_ILLEGAL_INSTRUCTION"
	case 0xC0000096:
		return "EXCEPTION_PRIV_INSTRUCTION"
	case 0xC0000094:
		return "EXCEPTION_INT_DIVIDE_BY_ZERO"
	case 0x80000003:
		return "EXCEPTION_BREAKPOINT"
	case 0xE06D7363:
		return "C++ exception"
	case 0xC0000017:
		return "STATUS_NO_MEMORY"
	}
	return fmt.Sprintf("0x%08X", code)
}
