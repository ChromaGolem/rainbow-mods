// Package crashtest builds small, valid Windows minidumps for tests.
package crashtest

import (
	"encoding/binary"
	"unicode/utf16"
)

// Module is a module to put in the dump.
type Module struct {
	Path    string
	Base    uint64
	Size    uint32
	Version [4]uint16 // file version, zero to leave VS_FIXEDFILEINFO empty
}

// Dump describes the minidump to build.
type Dump struct {
	Code    uint32
	Address uint64
	Modules []Module
	Stack   []uint64 // qwords on the crashing thread's stack, from RSP up
}

// Build lays out header, directory, exception (with an x64 context), module
// list and thread list the way MiniDumpWriteDump does.
func (d Dump) Build() []byte {
	le := binary.LittleEndian
	var b []byte
	u32 := func(v uint32) { b = le.AppendUint32(b, v) }
	u64 := func(v uint64) { b = le.AppendUint64(b, v) }
	at := func(off int, v uint32) { le.PutUint32(b[off:], v) }

	const threadID = 4242
	const stackStart = 0x10000
	rsp := uint64(stackStart + 0x20)

	// Header (32 bytes) + 3 directory entries
	b = append(b, "MDMP"...)
	u32(0xA793)
	u32(3)
	u32(32)
	u32(0)
	u32(0)
	u64(0)
	dir := len(b)
	b = append(b, make([]byte, 3*12)...)

	// Module names
	nameRvas := make([]int, len(d.Modules))
	for i, m := range d.Modules {
		nameRvas[i] = len(b)
		u := utf16.Encode([]rune(m.Path))
		u32(uint32(len(u) * 2))
		for _, c := range u {
			b = le.AppendUint16(b, c)
		}
		b = le.AppendUint16(b, 0)
	}

	// Context: 1232 bytes, RSP at 0x98
	ctx := len(b)
	b = append(b, make([]byte, 1232)...)
	le.PutUint64(b[ctx+0x98:], rsp)

	// Stack memory: 0x20 bytes of padding below RSP, then the qwords
	stackRva := len(b)
	b = append(b, make([]byte, 0x20)...)
	for _, q := range d.Stack {
		u64(q)
	}
	stackSize := len(b) - stackRva

	// Exception stream (168 bytes)
	ex := len(b)
	u32(threadID)
	u32(0)
	u32(d.Code)
	u32(0)
	u64(0)
	u64(d.Address)
	u32(0)
	u32(0)
	b = append(b, make([]byte, 15*8)...)
	u32(1232)
	u32(uint32(ctx))

	// Module list
	ml := len(b)
	u32(uint32(len(d.Modules)))
	for i, m := range d.Modules {
		u64(m.Base)
		u32(m.Size)
		u32(0)
		u32(0)
		u32(uint32(nameRvas[i]))
		vs := make([]byte, 52)
		if m.Version != [4]uint16{} {
			le.PutUint32(vs[0:], 0xFEEF04BD)
			le.PutUint32(vs[8:], uint32(m.Version[0])<<16|uint32(m.Version[1]))
			le.PutUint32(vs[12:], uint32(m.Version[2])<<16|uint32(m.Version[3]))
		}
		b = append(b, vs...)
		b = append(b, make([]byte, 8+8+8+8)...)
	}

	// Thread list: one other thread, then the crashing one
	tl := len(b)
	u32(2)
	for _, id := range []uint32{1, threadID} {
		u32(id)
		u32(0)
		u32(0)
		u32(0)
		u64(0)
		u64(stackStart)
		u32(uint32(stackSize))
		u32(uint32(stackRva))
		u32(1232)
		u32(uint32(ctx))
	}

	for i, s := range [][3]int{{6, 168, ex}, {4, tl - ml, ml}, {3, len(b) - tl, tl}} {
		at(dir+i*12, uint32(s[0]))
		at(dir+i*12+4, uint32(s[1]))
		at(dir+i*12+8, uint32(s[2]))
	}
	return b
}
