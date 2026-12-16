package application

import (
	"context"
	"fmt"
	"strings"
	"time"

	"github.com/rabbicse/aspdotnetcore-ddd-cleanarchitecture-microservices/microservices/Audit/internal/domain/audit"
)

// Rejected is a message that can never become an audit entry (missing or malformed headers). The consumer moves it
// to the dead-letter topic instead of retrying it forever.
type Rejected struct {
	Message Message
	Reason  error
}

// Recorder turns messages read from the bus into audit entries and appends them.
type Recorder struct {
	store Store
	now   func() time.Time
}

// NewRecorder returns a recorder that stores through store and stamps entries with now().
func NewRecorder(store Store, now func() time.Time) *Recorder {
	if now == nil {
		now = time.Now
	}
	return &Recorder{store: store, now: now}
}

// Record appends one entry per valid message, in a single store call. Messages that cannot be audited are returned
// as rejected and are not stored. A message whose event id already appeared earlier in the batch is skipped.
//
// A non-nil error means the store failed and nothing can be assumed stored: the caller retries the whole batch,
// which is safe because the store is idempotent by event id.
func (r *Recorder) Record(ctx context.Context, messages []Message) ([]Rejected, error) {
	recordedOn := r.now().UTC()
	entries := make([]audit.Entry, 0, len(messages))
	seen := make(map[string]struct{}, len(messages))
	var rejected []Rejected

	for _, m := range messages {
		entry, err := toEntry(m, recordedOn)
		if err != nil {
			rejected = append(rejected, Rejected{Message: m, Reason: err})
			continue
		}

		if _, dup := seen[entry.EventID()]; dup {
			continue
		}
		seen[entry.EventID()] = struct{}{}
		entries = append(entries, entry)
	}

	if len(entries) > 0 {
		if err := r.store.Append(ctx, entries); err != nil {
			return nil, fmt.Errorf("append %d audit entries: %w", len(entries), err)
		}
	}

	return rejected, nil
}

func toEntry(m Message, recordedOn time.Time) (audit.Entry, error) {
	occurredOn, err := parseOccurredOn(m.Headers[HeaderOccurredOn])
	if err != nil {
		return audit.Entry{}, err
	}

	return audit.NewEntry(audit.NewEntryParams{
		EventID:    m.Headers[HeaderEventID],
		EventName:  m.Headers[HeaderEventName],
		SubjectID:  m.Key,
		OccurredOn: occurredOn,
		RecordedOn: recordedOn,
		Position:   m.Position,
		TraceID:    TraceIDFrom(m.Headers[HeaderTraceParent]),
	})
}

// parseOccurredOn reads the ISO 8601 round-trip time .NET writes ("2026-12-16T09:30:00.1234567Z"); RFC 3339 with
// any fraction parses it.
func parseOccurredOn(value string) (time.Time, error) {
	if strings.TrimSpace(value) == "" {
		return time.Time{}, fmt.Errorf("%w: header %q is missing", audit.ErrInvalidEntry, HeaderOccurredOn)
	}

	t, err := time.Parse(time.RFC3339Nano, strings.TrimSpace(value))
	if err != nil {
		return time.Time{}, fmt.Errorf("%w: header %q is not an ISO 8601 time", audit.ErrInvalidEntry, HeaderOccurredOn)
	}
	return t, nil
}

// TraceIDFrom extracts the trace id from a W3C traceparent ("00-<trace id>-<span id>-<flags>"). It returns "" for a
// missing or malformed value: a broken trace header is no reason to lose an audit entry.
func TraceIDFrom(traceparent string) string {
	parts := strings.Split(strings.TrimSpace(traceparent), "-")
	if len(parts) != 4 || len(parts[1]) != 32 || parts[1] == strings.Repeat("0", 32) {
		return ""
	}

	for _, c := range parts[1] {
		if !strings.ContainsRune("0123456789abcdefABCDEF", c) {
			return ""
		}
	}
	return strings.ToLower(parts[1])
}
