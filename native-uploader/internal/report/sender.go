package report

import (
	"bytes"
	"compress/gzip"
	"context"
	"crypto/hmac"
	"crypto/sha256"
	"encoding/base64"
	"encoding/json"
	"fmt"
	"io"
	"net/http"
	"strconv"
	"strings"
	"time"
)

// DefaultHost is where events go unless RAINBOW_HOST or --host says otherwise.
const DefaultHost = "https://rainbowanalytics.gg"

// Outcome of one send.
type Outcome int

const (
	Sent        Outcome = iota // stored (or deliberately dropped by the server's rate limit: never resend)
	Retry                      // network or server trouble: keep it queued
	Rejected                   // the server refused it for good (unknown key, invalid): drop it
	RateLimited                // stored nothing new; wait RetryAfter before sending more for this key
)

// Result describes what happened.
type Result struct {
	Outcome    Outcome
	Status     int
	RetryAfter time.Duration
	Detail     string
}

// Sender posts event batches to the collector.
type Sender struct {
	Host   string
	Client *http.Client
}

// NewSender uses the default host when host is empty.
func NewSender(host string) *Sender {
	if host == "" {
		host = DefaultHost
	}
	return &Sender{Host: strings.TrimRight(host, "/"), Client: &http.Client{Timeout: 30 * time.Second}}
}

// Send posts events for one mod key: gzipped JSON, signed with the mod key
// the way the collector expects (mod keys are send-only, so the key is all
// there is to sign with).
func (s *Sender) Send(ctx context.Context, key string, events []Event) Result {
	body, err := json.Marshal(events)
	if err != nil {
		return Result{Outcome: Rejected, Detail: err.Error()}
	}
	var gz bytes.Buffer
	w := gzip.NewWriter(&gz)
	w.Write(body)
	w.Close()

	req, err := http.NewRequestWithContext(ctx, http.MethodPost, s.Host+"/v2/"+key+"/events", bytes.NewReader(gz.Bytes()))
	if err != nil {
		return Result{Outcome: Rejected, Detail: err.Error()}
	}
	mac := hmac.New(sha256.New, []byte(key))
	mac.Write(gz.Bytes())
	req.Header.Set("Content-Type", "application/json")
	req.Header.Set("Content-Encoding", "gzip")
	req.Header.Set("Authorization", base64.StdEncoding.EncodeToString(mac.Sum(nil)))
	req.Header.Set("User-Agent", SDKVersion)

	resp, err := s.Client.Do(req)
	if err != nil {
		return Result{Outcome: Retry, Detail: err.Error()}
	}
	defer resp.Body.Close()
	raw, _ := io.ReadAll(io.LimitReader(resp.Body, 64<<10))
	res := Result{Status: resp.StatusCode, Detail: strings.TrimSpace(string(raw))}

	switch {
	case resp.StatusCode == http.StatusOK:
		var reply struct {
			RateLimited bool `json:"rate_limited"`
			RetryAfter  int  `json:"retry_after"`
		}
		json.Unmarshal(raw, &reply)
		if reply.RateLimited {
			// Over the per-install limit: what was dropped stays dropped
			res.Outcome = RateLimited
			res.RetryAfter = retryAfter(resp.Header.Get("Retry-After"), reply.RetryAfter)
			return res
		}
		res.Outcome = Sent
	case resp.StatusCode == http.StatusTooManyRequests || resp.StatusCode >= 500:
		res.Outcome = Retry
		res.RetryAfter = retryAfter(resp.Header.Get("Retry-After"), 0)
	default:
		res.Outcome = Rejected
		if resp.StatusCode == http.StatusUnauthorized {
			res.Detail = "the server doesn't know this mod key (" + res.Detail + ")"
		}
	}
	return res
}

func retryAfter(header string, body int) time.Duration {
	if n, err := strconv.Atoi(strings.TrimSpace(header)); err == nil && n > 0 {
		return time.Duration(n) * time.Second
	}
	if body > 0 {
		return time.Duration(body) * time.Second
	}
	return 0
}

// String is a short, human description of a result.
func (r Result) String() string {
	switch r.Outcome {
	case Sent:
		return "sent"
	case RateLimited:
		return fmt.Sprintf("the server is limiting reports from this install for %s", r.RetryAfter)
	case Retry:
		if r.Status == 0 {
			return "couldn't reach the server (" + r.Detail + "); it'll be sent next time"
		}
		return fmt.Sprintf("the server answered %d; it'll be sent next time", r.Status)
	default:
		return fmt.Sprintf("the server refused it (%d %s)", r.Status, r.Detail)
	}
}
