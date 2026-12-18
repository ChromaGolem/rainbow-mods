package app

import (
	"bufio"
	"fmt"
	"io"
	"os"
	"strings"
)

// ConsoleAsker asks in the terminal window.
type ConsoleAsker struct {
	In  *bufio.Reader
	Out io.Writer
}

// Ask shows the summary and waits for an answer; "s" prints the exact JSON first.
func (c ConsoleAsker) Ask(summary, preview string) Answer {
	fmt.Fprintf(c.Out, "\n%s\n\nThe exact report is in %s\n", summary, preview)
	for {
		fmt.Fprint(c.Out, "\nSend it? [y] yes  [n] no  [a] always send  [v] never send  [s] show the report: ")
		line, err := c.In.ReadString('\n')
		if err != nil && line == "" {
			return No
		}
		switch strings.ToLower(strings.TrimSpace(line)) {
		case "y", "yes":
			return Yes
		case "n", "no", "":
			return No
		case "a", "always":
			return AlwaysSend
		case "v", "never":
			return NeverSend
		case "s", "show":
			if raw, err := os.ReadFile(preview); err == nil {
				fmt.Fprintf(c.Out, "\n%s\n", raw)
			}
		}
	}
}

// Notice prints the notice and asks to continue.
func (c ConsoleAsker) Notice(text, preview string) bool {
	fmt.Fprintf(c.Out, "\n%s\n\nThe exact report is in %s\nSend it? [Y/n]: ", text, preview)
	line, _ := c.In.ReadString('\n')
	return !strings.HasPrefix(strings.ToLower(strings.TrimSpace(line)), "n")
}

// NoAsker answers no without asking, for runs with nobody to ask.
type NoAsker struct{}

// Ask always declines.
func (NoAsker) Ask(string, string) Answer { return No }

// Notice can't be shown, so nothing is sent.
func (NoAsker) Notice(string, string) bool { return false }
