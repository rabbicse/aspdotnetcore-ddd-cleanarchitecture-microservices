// Package audit is the domain of the audit trail: one Entry per integration event seen on the bus.
//
// The domain has no dependencies beyond the standard library. An Entry records that an event happened (its id,
// name, subject and time) and where it was read from. It never holds the event payload, so personal data cannot
// reach the audit store.
package audit

import (
	"errors"
	"fmt"
	"regexp"
	"strings"
	"time"
)

// ErrInvalidEntry is wrapped by every validation failure from NewEntry.
var ErrInvalidEntry = errors.New("invalid audit entry")

// MaxSubjectIDLength caps the subject id (the Kafka message key).
const MaxSubjectIDLength = 200

var (
	// Wire names look like "kyc.customer-created.v1": source, then a dot-separated name, then the version.
	eventNamePattern = regexp.MustCompile(`^[a-z0-9-]+(\.[a-z0-9-]+)+\.v[0-9]+$`)
	uuidPattern      = regexp.MustCompile(`^[0-9a-f]{8}-[0-9a-f]{4}-[0-9a-f]{4}-[0-9a-f]{4}-[0-9a-f]{12}$`)
	traceIDPattern   = regexp.MustCompile(`^[0-9a-f]{32}$`)
)

const zeroUUID = "00000000-0000-0000-0000-000000000000"

// Position is where on the bus an event was read. Together with the topic it identifies one delivery.
type Position struct {
	Topic     string
	Partition int32
	Offset    int64
}

// Entry is one audited event. It is immutable: the audit trail is append only, so there is nothing to change.
// Times are UTC with millisecond precision, the precision the store keeps.
type Entry struct {
	eventID    string
	eventName  string
	source     string
	subjectID  string
	occurredOn time.Time
	recordedOn time.Time
	position   Position
	traceID    string
}

// NewEntryParams are the facts NewEntry checks.
type NewEntryParams struct {
	EventID    string
	EventName  string
	SubjectID  string
	OccurredOn time.Time
	RecordedOn time.Time
	Position   Position
	// TraceID is the W3C trace id (32 lowercase hex characters), or empty when the event carried no trace context.
	TraceID string
}

// NewEntry validates p and returns the entry. Every failure wraps ErrInvalidEntry.
func NewEntry(p NewEntryParams) (Entry, error) {
	eventID := strings.ToLower(strings.TrimSpace(p.EventID))
	if !uuidPattern.MatchString(eventID) || eventID == zeroUUID {
		return Entry{}, invalid("event id %q is not a UUID", p.EventID)
	}

	name := strings.TrimSpace(p.EventName)
	if !eventNamePattern.MatchString(name) {
		return Entry{}, invalid("event name %q is not a versioned wire name like source.event-name.v1", p.EventName)
	}

	if len(p.SubjectID) > MaxSubjectIDLength {
		return Entry{}, invalid("subject id is longer than %d characters", MaxSubjectIDLength)
	}

	if p.OccurredOn.IsZero() {
		return Entry{}, invalid("occurred-on time is missing")
	}

	if p.RecordedOn.IsZero() {
		return Entry{}, invalid("recorded-on time is missing")
	}

	if strings.TrimSpace(p.Position.Topic) == "" {
		return Entry{}, invalid("topic is missing")
	}

	if p.Position.Partition < 0 || p.Position.Offset < 0 {
		return Entry{}, invalid("position %d/%d is negative", p.Position.Partition, p.Position.Offset)
	}

	traceID := strings.ToLower(p.TraceID)
	if traceID != "" && !traceIDPattern.MatchString(traceID) {
		return Entry{}, invalid("trace id %q is not 32 hex characters", p.TraceID)
	}

	return Entry{
		eventID:    eventID,
		eventName:  name,
		source:     name[:strings.IndexByte(name, '.')],
		subjectID:  p.SubjectID,
		occurredOn: p.OccurredOn.UTC().Truncate(time.Millisecond),
		recordedOn: p.RecordedOn.UTC().Truncate(time.Millisecond),
		position:   p.Position,
		traceID:    traceID,
	}, nil
}

// Restore rebuilds an entry read back from the store. It trusts the store, which only ever holds entries that
// passed NewEntry.
func Restore(eventID, eventName, subjectID string, occurredOn, recordedOn time.Time, position Position, traceID string) Entry {
	source := eventName
	if i := strings.IndexByte(eventName, '.'); i > 0 {
		source = eventName[:i]
	}

	return Entry{
		eventID:    eventID,
		eventName:  eventName,
		source:     source,
		subjectID:  subjectID,
		occurredOn: occurredOn.UTC(),
		recordedOn: recordedOn.UTC(),
		position:   position,
		traceID:    traceID,
	}
}

// EventID is the integration event's id: the idempotency key of the audit trail.
func (e Entry) EventID() string { return e.eventID }

// EventName is the versioned wire name, for example "kyc.customer-created.v1".
func (e Entry) EventName() string { return e.eventName }

// Source is the service that published the event: the part of the name before the first dot ("kyc").
func (e Entry) Source() string { return e.source }

// SubjectID is what the event is about (the message key, for example a customer id). It may be empty.
func (e Entry) SubjectID() string { return e.subjectID }

// OccurredOn is when the publisher says the event happened (UTC).
func (e Entry) OccurredOn() time.Time { return e.occurredOn }

// RecordedOn is when the audit trail first stored the event (UTC).
func (e Entry) RecordedOn() time.Time { return e.recordedOn }

// Position is where the event was read from.
func (e Entry) Position() Position { return e.position }

// TraceID links the entry to the distributed trace that produced the event. It may be empty.
func (e Entry) TraceID() string { return e.traceID }

func invalid(format string, args ...any) error {
	return fmt.Errorf("%w: %s", ErrInvalidEntry, fmt.Sprintf(format, args...))
}
