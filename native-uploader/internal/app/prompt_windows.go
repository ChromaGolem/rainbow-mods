//go:build windows

package app

import (
	"golang.org/x/sys/windows"
)

// DialogAsker asks in a Windows message box, for runs without a console
// (after the game closes, or watching in the background).
type DialogAsker struct{}

// Ask shows Yes / No / Cancel: Cancel means "don't ask again, never send".
func (DialogAsker) Ask(summary, preview string) Answer {
	text := summary + "\n\nThe exact report is saved in:\n" + preview +
		"\n\nYes: send it.   No: don't send it.   Cancel: never send reports and stop asking."
	title, _ := windows.UTF16PtrFromString("Rainbow Crash Reporter")
	body, _ := windows.UTF16PtrFromString(text)
	const (
		mbYesNoCancel   = 0x00000003
		mbIconQuestion  = 0x00000020
		mbSetForeground = 0x00010000
		mbTopMost       = 0x00040000
		idYes           = 6
		idCancel        = 2
	)
	switch r, _ := windows.MessageBox(0, body, title, mbYesNoCancel|mbIconQuestion|mbSetForeground|mbTopMost); r {
	case idYes:
		return Yes
	case idCancel:
		return NeverSend
	}
	return No
}

// Notice shows the one-time notice: OK sends, Cancel turns reports off.
func (DialogAsker) Notice(text, preview string) bool {
	title, _ := windows.UTF16PtrFromString("Rainbow Analytics")
	body, _ := windows.UTF16PtrFromString(text + "\n\nThe exact report is saved in:\n" + preview)
	const (
		mbOKCancel       = 0x00000001
		mbIconInfo       = 0x00000040
		mbSetForeground2 = 0x00010000
		mbTopMost2       = 0x00040000
		idOK             = 1
	)
	r, _ := windows.MessageBox(0, body, title, mbOKCancel|mbIconInfo|mbSetForeground2|mbTopMost2)
	return r == idOK
}

// GUIAsker is the asker for runs without a console.
func GUIAsker() Asker { return DialogAsker{} }
