package application

import (
	"context"
	"fmt"
	"strings"
	"time"

	"github.com/rabbicse/aspdotnetcore-ddd-cleanarchitecture-microservices/microservices/Analytics/internal/domain/facts"
)

// Rejected is a message that can never become a fact (missing or malformed headers, or a payload that breaks the
// contract). The consumer moves it to the dead-letter topic instead of retrying it forever.
type Rejected struct {
	Message Message
	Reason  error
}

// Result says what happened to a batch.
type Result struct {
	Stored   int        // facts handed to the store
	Skipped  int        // events analytics does not keep, and repeats within the batch
	Rejected []Rejected // to dead-letter
}

// Ingestor turns messages read from the bus into facts and appends them.
type Ingestor struct {
	store Store
	now   func() time.Time
}

// NewIngestor returns an ingestor that stores through store and stamps facts with now().
func NewIngestor(store Store, now func() time.Time) *Ingestor {
	if now == nil {
		now = time.Now
	}
	return &Ingestor{store: store, now: now}
}

// Ingest appends one fact per valid message of a known event, in a single store call. A message whose event id
// already appeared earlier in the batch is skipped.
//
// A non-nil error means the store failed and nothing can be assumed stored: the caller retries the whole batch,
// which is safe because the store is idempotent by event id.
func (in *Ingestor) Ingest(ctx context.Context, messages []Message) (Result, error) {
	recordedOn := in.now().UTC()
	seen := make(map[string]struct{}, len(messages))
	var batch facts.Batch
	var result Result

	for _, m := range messages {
		name := strings.TrimSpace(m.Headers[HeaderEventName])
		env, err := envelope(m, name, recordedOn)
		if err != nil {
			result.Rejected = append(result.Rejected, Rejected{Message: m, Reason: err})
			continue
		}
		if !Known(env.EventName) {
			result.Skipped++
			continue
		}
		if _, dup := seen[env.EventID]; dup {
			result.Skipped++
			continue
		}
		if err := decode(env, m.Value, &batch); err != nil {
			result.Rejected = append(result.Rejected, Rejected{Message: m, Reason: err})
			continue
		}
		seen[env.EventID] = struct{}{}
	}

	if batch.Len() > 0 {
		if err := in.store.Append(ctx, batch); err != nil {
			return Result{}, fmt.Errorf("append %d facts: %w", batch.Len(), err)
		}
	}
	result.Stored = batch.Len()
	return result, nil
}

func envelope(m Message, name string, recordedOn time.Time) (facts.Envelope, error) {
	occurred := strings.TrimSpace(m.Headers[HeaderOccurredOn])
	if occurred == "" {
		return facts.Envelope{}, facts.Invalid("header %q is missing", HeaderOccurredOn)
	}
	// .NET writes the round-trip format ("2026-12-16T09:30:00.1234567Z"); RFC 3339 with any fraction parses it.
	occurredOn, err := time.Parse(time.RFC3339Nano, occurred)
	if err != nil {
		return facts.Envelope{}, facts.Invalid("header %q is not an ISO 8601 time", HeaderOccurredOn)
	}
	return facts.NewEnvelope(m.Headers[HeaderEventID], name, occurredOn, recordedOn)
}
