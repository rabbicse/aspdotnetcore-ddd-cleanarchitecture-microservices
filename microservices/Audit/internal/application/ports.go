// Package application holds the audit trail's use cases: recording events read from the bus and querying the trail.
// It depends on the domain only; storage and transport are ports implemented under internal/infrastructure.
package application

import (
	"context"
	"time"

	"github.com/rabbicse/aspdotnetcore-ddd-cleanarchitecture-microservices/microservices/Audit/internal/domain/audit"
)

// Header names every service puts on its integration events (the same as Mehedi.EventBus).
const (
	HeaderEventName   = "event-name"
	HeaderEventID     = "event-id"
	HeaderOccurredOn  = "occurred-on"
	HeaderTraceParent = "traceparent"
)

// Store is the append-only audit store.
type Store interface {
	// Append stores entries. It is idempotent by event id: appending an entry whose event id is already stored
	// must not create a second visible entry. That is what makes at-least-once delivery safe.
	Append(ctx context.Context, entries []audit.Entry) error

	// Find returns entries matching q, newest first, at most q.Limit of them, after the cursor position if set.
	Find(ctx context.Context, q StoreQuery) ([]audit.Entry, error)

	// Get returns the entry with the event id, or found=false.
	Get(ctx context.Context, eventID string) (entry audit.Entry, found bool, err error)
}

// StoreQuery is a validated query for the store.
type StoreQuery struct {
	SubjectID string
	Source    string
	EventName string
	From      time.Time // inclusive; zero means no lower bound
	To        time.Time // exclusive; zero means no upper bound
	Limit     int
	After     *Cursor // continue after this entry (in newest-first order)
}

// Cursor is the position of the last entry of a page: entries are ordered by (OccurredOn, EventID) descending.
type Cursor struct {
	OccurredOn time.Time
	EventID    string
}

// Message is one event as read from the bus. The payload is deliberately absent: the audit trail never reads it.
type Message struct {
	Headers  map[string]string
	Key      string
	Position audit.Position
}
