package app

import (
	"crypto/rand"
	"encoding/hex"
	"encoding/json"
	"os"
	"path/filepath"
	"strings"
	"time"

	"github.com/ChromaGolem/rainbow-mods/native-uploader/internal/report"
)

// Consent modes. Nothing is ever sent in "ask" mode without the player saying yes.
// In "always" mode the player sees a one-time notice before the first report.
const (
	ConsentAsk    = "ask"
	ConsentAlways = "always"
	ConsentNever  = "never"
)

// DefaultConsent applies until the player (or RainbowAnalytics.ini) chooses.
const DefaultConsent = ConsentAlways

// State is everything the reporter remembers, in one JSON file next to its
// queue: %LOCALAPPDATA%\RainbowCrashReporter\state.json.
type State struct {
	Consent     string            `json:"consent,omitempty"`      // "" until the player chooses (treated as ask)
	NoticeShown bool              `json:"notice_shown,omitempty"` // the one-time "reports are sent" notice
	Development bool              `json:"development,omitempty"`
	Host        string            `json:"host,omitempty"`
	GameDirs    map[string]string `json:"game_dirs,omitempty"`
	MO2         []string          `json:"mo2,omitempty"`
	InstallIDs  map[string]string `json:"install_ids,omitempty"`  // game key|folder -> random id
	Handled     map[string]int64  `json:"handled,omitempty"`      // crash file -> when it was dealt with
	PausedUntil map[string]int64  `json:"paused_until,omitempty"` // mod key -> unix time (server rate limit)
	Queue       []Queued          `json:"queue,omitempty"`        // events waiting for the network

	path string
}

// Queued is an event the player agreed to send that hasn't reached the server yet.
type Queued struct {
	Key   string       `json:"key"`
	Mod   string       `json:"mod"`
	Event report.Event `json:"event"`
}

const (
	maxQueue   = 200
	handledTTL = 60 * 24 * time.Hour
)

// Dir is where state, previews and the sent log live.
func Dir(p Platform) string {
	if d := os.Getenv("RAINBOW_REPORTER_DIR"); d != "" {
		return d
	}
	base := p.LocalAppData
	if base == "" {
		base, _ = os.UserConfigDir()
	}
	return filepath.Join(base, "RainbowCrashReporter")
}

// LoadState reads the state file, or starts a fresh one.
func LoadState(dir string) *State {
	s := &State{path: filepath.Join(dir, "state.json")}
	if raw, err := os.ReadFile(s.path); err == nil {
		json.Unmarshal(raw, s)
	}
	if s.GameDirs == nil {
		s.GameDirs = map[string]string{}
	}
	if s.InstallIDs == nil {
		s.InstallIDs = map[string]string{}
	}
	if s.Handled == nil {
		s.Handled = map[string]int64{}
	}
	if s.PausedUntil == nil {
		s.PausedUntil = map[string]int64{}
	}
	return s
}

// Save writes the state atomically.
func (s *State) Save() error {
	cutoff := time.Now().Add(-handledTTL).Unix()
	for k, t := range s.Handled {
		if t < cutoff {
			delete(s.Handled, k)
		}
	}
	if len(s.Queue) > maxQueue {
		s.Queue = s.Queue[len(s.Queue)-maxQueue:]
	}
	if err := os.MkdirAll(filepath.Dir(s.path), 0o755); err != nil {
		return err
	}
	raw, _ := json.MarshalIndent(s, "", "  ")
	tmp := s.path + ".tmp"
	if err := os.WriteFile(tmp, raw, 0o644); err != nil {
		return err
	}
	return os.Rename(tmp, s.path)
}

// ConsentMode is the player's choice, or DefaultConsent until they've made one.
func (s *State) ConsentMode() string {
	switch s.Consent {
	case ConsentAsk, ConsentAlways, ConsentNever:
		return s.Consent
	}
	return DefaultConsent
}

// InstallID is a random id for one game install, made the first time it's
// needed. It isn't derived from anything about the player or the PC.
func (s *State) InstallID(game, dir string) string {
	k := game + "|" + strings.ToLower(filepath.Clean(dir))
	if id, ok := s.InstallIDs[k]; ok {
		return id
	}
	b := make([]byte, 16)
	rand.Read(b)
	b[6] = b[6]&0x0f | 0x40
	b[8] = b[8]&0x3f | 0x80
	h := hex.EncodeToString(b)
	id := h[0:8] + "-" + h[8:12] + "-" + h[12:16] + "-" + h[16:20] + "-" + h[20:]
	s.InstallIDs[k] = id
	return id
}
