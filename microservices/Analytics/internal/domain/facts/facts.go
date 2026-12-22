// Package facts is the domain of the analytics service: one fact per integration event, holding ids, statuses,
// amounts, reason codes and times only.
//
// The domain has no dependencies beyond the standard library. A fact type has no field for personal data (no name,
// no owner id, no beneficiary or bank reference), so nothing personal can reach the analytics store even by
// mistake: the payload fields that carry it are never decoded (see the application's contract).
package facts

import (
	"errors"
	"fmt"
	"regexp"
	"strings"
	"time"
)

// ErrInvalidEvent is wrapped by every validation failure: the message can never become a fact, so the consumer
// dead-letters it.
var ErrInvalidEvent = errors.New("invalid event")

var (
	// Wire names look like "kyc.customer-created.v1".
	eventNamePattern = regexp.MustCompile(`^[a-z0-9-]+(\.[a-z0-9-]+)+\.v[0-9]+$`)
	uuidPattern      = regexp.MustCompile(`^[0-9a-f]{8}-[0-9a-f]{4}-[0-9a-f]{4}-[0-9a-f]{4}-[0-9a-f]{12}$`)
	currencyPattern  = regexp.MustCompile(`^[A-Z]{3}$`)
	reasonPattern    = regexp.MustCompile(`^[a-z0-9][a-z0-9-]{0,63}$`)
)

// ZeroUUID stands for "none" in UUID columns (ClickHouse UUID columns are not nullable here, to keep them cheap).
const ZeroUUID = "00000000-0000-0000-0000-000000000000"

// Envelope is what every fact shares: the event's identity and times.
type Envelope struct {
	EventID    string    // lower-case UUID: the idempotency key
	EventName  string    // versioned wire name
	OccurredOn time.Time // business time (UTC, ms)
	RecordedOn time.Time // when the consumer first stored it (UTC, ms)
}

// NewEnvelope validates the header values. Every failure wraps ErrInvalidEvent.
func NewEnvelope(eventID, eventName string, occurredOn, recordedOn time.Time) (Envelope, error) {
	id, err := ID("event id", eventID)
	if err != nil {
		return Envelope{}, err
	}
	name := strings.TrimSpace(eventName)
	if !eventNamePattern.MatchString(name) {
		return Envelope{}, Invalid("event name %q is not a versioned wire name like source.event-name.v1", eventName)
	}
	if occurredOn.IsZero() {
		return Envelope{}, Invalid("occurred-on time is missing")
	}
	if recordedOn.IsZero() {
		return Envelope{}, Invalid("recorded-on time is missing")
	}
	return Envelope{
		EventID:    id,
		EventName:  name,
		OccurredOn: occurredOn.UTC().Truncate(time.Millisecond),
		RecordedOn: recordedOn.UTC().Truncate(time.Millisecond),
	}, nil
}

// CustomerEvent is a KYC lifecycle step (kyc.customers). The name the created and updated events carry is not here.
type CustomerEvent struct {
	Envelope
	CustomerID   string
	Status       string // created/updated only: the KYC status name ("Pending")
	DocumentKind string // document-uploaded only
}

// Wallet operations recorded from wallet.events.
const (
	OperationWalletOpened        = "wallet-opened"
	OperationTopUp               = "top-up"
	OperationTopUpDeclined       = "top-up-declined"
	OperationTransferCompleted   = "transfer-completed"
	OperationTransferRejected    = "transfer-rejected"
	OperationWithdrawalCompleted = "withdrawal-completed"
	OperationWithdrawalFailed    = "withdrawal-failed"
)

// WalletOperation is one wallet.events event. OperationID is what the operation is about (the wallet for an
// opening, the top-up, transfer or withdrawal id otherwise): the business key a repeat is recognised by.
type WalletOperation struct {
	Envelope
	Operation              string
	WalletID               string
	CustomerID             string
	OperationID            string
	CounterpartyWalletID   string // transfers: the recipient's wallet; ZeroUUID otherwise
	CounterpartyCustomerID string
	Amount                 int64 // minor units
	Currency               string
	ReasonCode             string
}

// TransferRequest is a transfer accepted by Wallet and sent to screening (screening.requests).
type TransferRequest struct {
	Envelope
	TransferID          string
	SenderWalletID      string
	SenderCustomerID    string
	RecipientWalletID   string
	RecipientCustomerID string
	Amount              int64
	Currency            string
}

// PayoutRequest is a withdrawal Wallet asked Payout to pay (payout.requests). The beneficiary reference is not here.
type PayoutRequest struct {
	Envelope
	WithdrawalID string
	WalletID     string
	Amount       int64
	Currency     string
}

// Payout outcomes.
const (
	PayoutSucceeded = "succeeded"
	PayoutFailed    = "failed"
)

// PayoutResult is Payout's answer (payout.results). The bank reference is not here.
type PayoutResult struct {
	Envelope
	PayoutID     string
	WithdrawalID string
	Outcome      string
	Attempts     uint32
	ReasonCode   string
}

// Screening subjects and outcomes.
const (
	SubjectCustomer  = "customer"
	SubjectTransfer  = "transfer"
	ScreeningCleared = "cleared"
	ScreeningFlagged = "flagged"
)

// ScreeningResult is a screening outcome (screening.results).
type ScreeningResult struct {
	Envelope
	ScreeningID string
	SubjectKind string
	SubjectID   string
	Outcome     string
	ReasonCode  string
}

// Batch is a set of facts stored together, one slice per table.
type Batch struct {
	CustomerEvents   []CustomerEvent
	WalletOperations []WalletOperation
	TransferRequests []TransferRequest
	PayoutRequests   []PayoutRequest
	PayoutResults    []PayoutResult
	ScreeningResults []ScreeningResult
}

// Len is the number of facts in the batch.
func (b Batch) Len() int {
	return len(b.CustomerEvents) + len(b.WalletOperations) + len(b.TransferRequests) + len(b.PayoutRequests) +
		len(b.PayoutResults) + len(b.ScreeningResults)
}

// ID validates a required, non-zero UUID and returns it in lower case.
func ID(field, value string) (string, error) {
	id := strings.ToLower(strings.TrimSpace(value))
	if !uuidPattern.MatchString(id) || id == ZeroUUID {
		return "", Invalid("%s %q is not a UUID", field, value)
	}
	return id, nil
}

// OptionalID is ID, but an empty value is ZeroUUID.
func OptionalID(field, value string) (string, error) {
	if strings.TrimSpace(value) == "" {
		return ZeroUUID, nil
	}
	return ID(field, value)
}

// Money validates an amount in minor units and its ISO 4217 currency.
func Money(amount int64, currency string) (int64, string, error) {
	if amount <= 0 {
		return 0, "", Invalid("amount %d is not positive", amount)
	}
	c := strings.TrimSpace(currency)
	if !currencyPattern.MatchString(c) {
		return 0, "", Invalid("currency %q is not an ISO 4217 code", currency)
	}
	return amount, c, nil
}

// Currency validates an ISO 4217 code.
func Currency(currency string) (string, error) {
	c := strings.TrimSpace(currency)
	if !currencyPattern.MatchString(c) {
		return "", Invalid("currency %q is not an ISO 4217 code", currency)
	}
	return c, nil
}

// Reason validates a reason code ("amount-over-limit"). Codes are short kebab-case words, never free text, so no
// message, name or partner detail can slip through.
func Reason(value string, required bool) (string, error) {
	r := strings.TrimSpace(value)
	if r == "" && !required {
		return "", nil
	}
	if !reasonPattern.MatchString(r) {
		return "", Invalid("reason code %q is not a kebab-case code", value)
	}
	return r, nil
}

// Label validates a short enum value from a payload (a status or document kind): letters and digits only.
func Label(field, value string) (string, error) {
	v := strings.TrimSpace(value)
	if v == "" {
		return "", nil
	}
	if len(v) > 32 {
		return "", Invalid("%s is longer than 32 characters", field)
	}
	for _, c := range v {
		if !(c >= 'a' && c <= 'z' || c >= 'A' && c <= 'Z' || c >= '0' && c <= '9') {
			return "", Invalid("%s %q is not a single word", field, value)
		}
	}
	return v, nil
}

// Invalid returns an error wrapping ErrInvalidEvent.
func Invalid(format string, args ...any) error {
	return fmt.Errorf("%w: %s", ErrInvalidEvent, fmt.Sprintf(format, args...))
}
