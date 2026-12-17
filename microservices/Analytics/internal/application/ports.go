// Package application holds the analytics use cases: turning events read from the bus into facts (Ingestor) and
// answering the dashboard queries (Queries). It depends on the domain only; storage and transport are ports
// implemented under internal/infrastructure.
package application

import (
	"context"
	"time"

	"github.com/rabbicse/aspdotnetcore-ddd-cleanarchitecture-microservices/microservices/Analytics/internal/domain/facts"
)

// Header names every service puts on its integration events (the same as Mehedi.EventBus).
const (
	HeaderEventName   = "event-name"
	HeaderEventID     = "event-id"
	HeaderOccurredOn  = "occurred-on"
	HeaderTraceParent = "traceparent"
)

// Position is where on the bus a message was read.
type Position struct {
	Topic     string
	Partition int32
	Offset    int64
}

// Message is one event as read from the bus.
type Message struct {
	Headers  map[string]string
	Key      string
	Value    []byte
	Position Position
}

// Store is the fact store.
type Store interface {
	// Append stores the facts. It is idempotent by event id: appending a fact whose event id is already stored must
	// not change any answer. That is what makes at-least-once delivery safe.
	Append(ctx context.Context, batch facts.Batch) error
}

// Range is a validated, inclusive range of UTC days.
type Range struct {
	From time.Time // 00:00 UTC of the first day
	To   time.Time // 00:00 UTC of the last day (inclusive)
}

// Filter narrows a query.
type Filter struct {
	Range    Range
	Currency string // empty: every currency
}

// Reader answers the dashboard queries from the daily aggregates.
type Reader interface {
	Volumes(ctx context.Context, f Filter) ([]VolumeRow, error)
	TransferOutcomes(ctx context.Context, f Filter) ([]TransferOutcomeRow, error)
	KycFunnel(ctx context.Context, r Range) ([]KycDayRow, KycDecisionStats, error)
	Payouts(ctx context.Context, f Filter) ([]PayoutRow, error)
	Screenings(ctx context.Context, r Range) ([]ScreeningRow, error)
}

// VolumeRow is one day's count and amount of one kind of operation in one currency.
type VolumeRow struct {
	Day       string `json:"day,omitempty"`
	Operation string `json:"operation"`
	Currency  string `json:"currency"`
	Count     uint64 `json:"count"`
	Amount    int64  `json:"amount"`
}

// Durations summarises a set of durations in seconds. Nil fields mean there were none.
type Durations struct {
	AvgSeconds *float64 `json:"avgSeconds"`
	P50Seconds *float64 `json:"p50Seconds"`
	P95Seconds *float64 `json:"p95Seconds"`
}

// TransferOutcomeRow groups transfers by how they ended.
type TransferOutcomeRow struct {
	Outcome    string    `json:"outcome"` // completed | rejected | pending
	ReasonCode string    `json:"reasonCode,omitempty"`
	Currency   string    `json:"currency"`
	Count      uint64    `json:"count"`
	Amount     int64     `json:"amount"`
	Decision   Durations `json:"timeToDecision"`
}

// KycDayRow is one registration day's cohort: customers who registered that day and where they stand now.
type KycDayRow struct {
	Day        string `json:"day"`
	Registered uint64 `json:"registered"`
	Verified   uint64 `json:"verified"`
	Rejected   uint64 `json:"rejected"`
	Pending    uint64 `json:"pending"`
	Deleted    uint64 `json:"deleted"`
}

// KycDecisionStats is the time from registration to the first decision, over the range.
type KycDecisionStats = Durations

// PayoutRow groups payouts by outcome.
type PayoutRow struct {
	Outcome     string    `json:"outcome"` // succeeded | failed | pending
	ReasonCode  string    `json:"reasonCode,omitempty"`
	Currency    string    `json:"currency"`
	Count       uint64    `json:"count"`
	Amount      int64     `json:"amount"`
	AvgAttempts *float64  `json:"avgAttempts"`
	MaxAttempts uint32    `json:"maxAttempts"`
	Latency     Durations `json:"latency"`
}

// ScreeningRow counts screenings by subject and outcome.
type ScreeningRow struct {
	Subject    string `json:"subject"` // customer | transfer
	Outcome    string `json:"outcome"` // cleared | flagged
	ReasonCode string `json:"reasonCode,omitempty"`
	Count      uint64 `json:"count"`
}
