package application

import (
	"bytes"
	"encoding/json"
	"strings"

	"github.com/rabbicse/aspdotnetcore-ddd-cleanarchitecture-microservices/microservices/Analytics/internal/domain/facts"
)

// The events analytics reads (docs/events.md). Dispatch is on the event-name header, never on the topic or the
// payload's shape. Each payload struct below lists only the fields analytics keeps: encoding/json skips every other
// field, so KYC's firstName/lastName, the verified event's ownerId, the payout request's beneficiaryRef and the
// payout's bankReference are never even decoded.
const (
	EventCustomerCreated          = "kyc.customer-created.v1"
	EventCustomerUpdated          = "kyc.customer-updated.v1"
	EventCustomerVerified         = "kyc.customer-verified.v1"
	EventCustomerRejected         = "kyc.customer-rejected.v1"
	EventCustomerDeleted          = "kyc.customer-deleted.v1"
	EventCustomerDocumentUploaded = "kyc.customer-document-uploaded.v1"

	EventWalletOpened        = "wallet.opened.v1"
	EventWalletToppedUp      = "wallet.topped-up.v1"
	EventTopUpDeclined       = "wallet.top-up-declined.v1"
	EventTransferCompleted   = "wallet.transfer-completed.v1"
	EventTransferRejected    = "wallet.transfer-rejected.v1"
	EventWithdrawalCompleted = "wallet.withdrawal-completed.v1"
	EventWithdrawalFailed    = "wallet.withdrawal-failed.v1"

	EventTransferScreeningRequested = "wallet.transfer-screening-requested.v1"
	EventPayoutRequested            = "wallet.payout-requested.v1"

	EventScreeningCustomerCleared = "screening.customer-cleared.v1"
	EventScreeningCustomerFlagged = "screening.customer-flagged.v1"
	EventScreeningTransferCleared = "screening.transfer-cleared.v1"
	EventScreeningTransferFlagged = "screening.transfer-flagged.v1"

	EventPayoutSucceeded = "payout.succeeded.v1"
	EventPayoutFailed    = "payout.failed.v1"
)

type customerPayload struct {
	CustomerID string `json:"customerId"`
	Status     string `json:"status"`
	Kind       string `json:"kind"`
}

type walletPayload struct {
	WalletID            string `json:"walletId"`
	CustomerID          string `json:"customerId"`
	TopUpID             string `json:"topUpId"`
	TransferID          string `json:"transferId"`
	WithdrawalID        string `json:"withdrawalId"`
	SenderWalletID      string `json:"senderWalletId"`
	SenderCustomerID    string `json:"senderCustomerId"`
	RecipientWalletID   string `json:"recipientWalletId"`
	RecipientCustomerID string `json:"recipientCustomerId"`
	Amount              int64  `json:"amount"`
	Currency            string `json:"currency"`
	ReasonCode          string `json:"reasonCode"`
}

type screeningPayload struct {
	ScreeningID string `json:"screeningId"`
	CustomerID  string `json:"customerId"`
	TransferID  string `json:"transferId"`
	ReasonCode  string `json:"reasonCode"`
}

type payoutPayload struct {
	PayoutID     string `json:"payoutId"`
	WithdrawalID string `json:"withdrawalId"`
	Attempts     int64  `json:"attempts"`
	ReasonCode   string `json:"reasonCode"`
}

// Known reports whether analytics keeps facts for the event name. Other names (a new event, a v2 not yet read) are
// skipped, not dead-lettered: a consumer must not fail on an event it does not know.
func Known(eventName string) bool {
	_, ok := decoders[eventName]
	return ok
}

type decoder func(env facts.Envelope, payload []byte, b *facts.Batch) error

var decoders = map[string]decoder{
	EventCustomerCreated:          decodeCustomer,
	EventCustomerUpdated:          decodeCustomer,
	EventCustomerVerified:         decodeCustomer,
	EventCustomerRejected:         decodeCustomer,
	EventCustomerDeleted:          decodeCustomer,
	EventCustomerDocumentUploaded: decodeCustomer,

	EventWalletOpened:        decodeWallet,
	EventWalletToppedUp:      decodeWallet,
	EventTopUpDeclined:       decodeWallet,
	EventTransferCompleted:   decodeWallet,
	EventTransferRejected:    decodeWallet,
	EventWithdrawalCompleted: decodeWallet,
	EventWithdrawalFailed:    decodeWallet,

	EventTransferScreeningRequested: decodeTransferRequest,
	EventPayoutRequested:            decodePayoutRequest,

	EventScreeningCustomerCleared: decodeScreening,
	EventScreeningCustomerFlagged: decodeScreening,
	EventScreeningTransferCleared: decodeScreening,
	EventScreeningTransferFlagged: decodeScreening,

	EventPayoutSucceeded: decodePayoutResult,
	EventPayoutFailed:    decodePayoutResult,
}

// decode appends the fact for one known event to b. Errors wrap facts.ErrInvalidEvent.
func decode(env facts.Envelope, payload []byte, b *facts.Batch) error {
	return decoders[env.EventName](env, payload, b)
}

func unmarshal(payload []byte, v any) error {
	if len(bytes.TrimSpace(payload)) == 0 {
		return facts.Invalid("the payload is empty")
	}
	if err := json.Unmarshal(payload, v); err != nil {
		return facts.Invalid("the payload is not the expected JSON: %v", err)
	}
	return nil
}

func decodeCustomer(env facts.Envelope, payload []byte, b *facts.Batch) error {
	var p customerPayload
	if err := unmarshal(payload, &p); err != nil {
		return err
	}
	id, err := facts.ID("customerId", p.CustomerID)
	if err != nil {
		return err
	}
	e := facts.CustomerEvent{Envelope: env, CustomerID: id}
	switch env.EventName {
	case EventCustomerCreated, EventCustomerUpdated:
		if e.Status, err = facts.Label("status", p.Status); err != nil {
			return err
		}
	case EventCustomerDocumentUploaded:
		if e.DocumentKind, err = facts.Label("kind", p.Kind); err != nil {
			return err
		}
	}
	b.CustomerEvents = append(b.CustomerEvents, e)
	return nil
}

func decodeWallet(env facts.Envelope, payload []byte, b *facts.Batch) error {
	var p walletPayload
	if err := unmarshal(payload, &p); err != nil {
		return err
	}

	op := facts.WalletOperation{Envelope: env, CounterpartyWalletID: facts.ZeroUUID, CounterpartyCustomerID: facts.ZeroUUID}
	var err error
	switch env.EventName {
	case EventWalletOpened:
		op.Operation = facts.OperationWalletOpened
		if op.WalletID, err = facts.ID("walletId", p.WalletID); err != nil {
			return err
		}
		op.OperationID = op.WalletID
		if op.CustomerID, err = facts.ID("customerId", p.CustomerID); err != nil {
			return err
		}
		if op.Currency, err = facts.Currency(p.Currency); err != nil {
			return err
		}
		b.WalletOperations = append(b.WalletOperations, op)
		return nil

	case EventWalletToppedUp, EventTopUpDeclined:
		op.Operation = facts.OperationTopUp
		if env.EventName == EventTopUpDeclined {
			op.Operation = facts.OperationTopUpDeclined
		}
		err = ids(&op.WalletID, "walletId", p.WalletID, &op.CustomerID, "customerId", p.CustomerID,
			&op.OperationID, "topUpId", p.TopUpID)

	case EventTransferCompleted, EventTransferRejected:
		op.Operation = facts.OperationTransferCompleted
		if env.EventName == EventTransferRejected {
			op.Operation = facts.OperationTransferRejected
		}
		err = ids(&op.WalletID, "senderWalletId", p.SenderWalletID, &op.CustomerID, "senderCustomerId", p.SenderCustomerID,
			&op.OperationID, "transferId", p.TransferID)
		if err == nil && env.EventName == EventTransferCompleted {
			err = ids(&op.CounterpartyWalletID, "recipientWalletId", p.RecipientWalletID,
				&op.CounterpartyCustomerID, "recipientCustomerId", p.RecipientCustomerID)
		}

	case EventWithdrawalCompleted, EventWithdrawalFailed:
		op.Operation = facts.OperationWithdrawalCompleted
		if env.EventName == EventWithdrawalFailed {
			op.Operation = facts.OperationWithdrawalFailed
		}
		err = ids(&op.WalletID, "walletId", p.WalletID, &op.CustomerID, "customerId", p.CustomerID,
			&op.OperationID, "withdrawalId", p.WithdrawalID)
	}
	if err != nil {
		return err
	}

	if op.Amount, op.Currency, err = facts.Money(p.Amount, p.Currency); err != nil {
		return err
	}
	required := env.EventName == EventTransferRejected || env.EventName == EventWithdrawalFailed ||
		env.EventName == EventTopUpDeclined
	if op.ReasonCode, err = facts.Reason(p.ReasonCode, required); err != nil {
		return err
	}
	b.WalletOperations = append(b.WalletOperations, op)
	return nil
}

func decodeTransferRequest(env facts.Envelope, payload []byte, b *facts.Batch) error {
	var p walletPayload
	if err := unmarshal(payload, &p); err != nil {
		return err
	}
	r := facts.TransferRequest{Envelope: env}
	if err := ids(&r.TransferID, "transferId", p.TransferID,
		&r.SenderWalletID, "senderWalletId", p.SenderWalletID, &r.SenderCustomerID, "senderCustomerId", p.SenderCustomerID,
		&r.RecipientWalletID, "recipientWalletId", p.RecipientWalletID,
		&r.RecipientCustomerID, "recipientCustomerId", p.RecipientCustomerID); err != nil {
		return err
	}
	var err error
	if r.Amount, r.Currency, err = facts.Money(p.Amount, p.Currency); err != nil {
		return err
	}
	b.TransferRequests = append(b.TransferRequests, r)
	return nil
}

func decodePayoutRequest(env facts.Envelope, payload []byte, b *facts.Batch) error {
	var p walletPayload
	if err := unmarshal(payload, &p); err != nil {
		return err
	}
	r := facts.PayoutRequest{Envelope: env}
	if err := ids(&r.WithdrawalID, "withdrawalId", p.WithdrawalID, &r.WalletID, "walletId", p.WalletID); err != nil {
		return err
	}
	var err error
	if r.Amount, r.Currency, err = facts.Money(p.Amount, p.Currency); err != nil {
		return err
	}
	b.PayoutRequests = append(b.PayoutRequests, r)
	return nil
}

func decodeScreening(env facts.Envelope, payload []byte, b *facts.Batch) error {
	var p screeningPayload
	if err := unmarshal(payload, &p); err != nil {
		return err
	}
	r := facts.ScreeningResult{Envelope: env, Outcome: facts.ScreeningCleared}
	if strings.HasSuffix(env.EventName, "-flagged.v1") {
		r.Outcome = facts.ScreeningFlagged
	}

	subjectField, subject := "customerId", p.CustomerID
	r.SubjectKind = facts.SubjectCustomer
	if strings.HasPrefix(env.EventName, "screening.transfer-") {
		subjectField, subject = "transferId", p.TransferID
		r.SubjectKind = facts.SubjectTransfer
	}
	if err := ids(&r.ScreeningID, "screeningId", p.ScreeningID, &r.SubjectID, subjectField, subject); err != nil {
		return err
	}
	var err error
	if r.ReasonCode, err = facts.Reason(p.ReasonCode, r.Outcome == facts.ScreeningFlagged); err != nil {
		return err
	}
	b.ScreeningResults = append(b.ScreeningResults, r)
	return nil
}

func decodePayoutResult(env facts.Envelope, payload []byte, b *facts.Batch) error {
	var p payoutPayload
	if err := unmarshal(payload, &p); err != nil {
		return err
	}
	r := facts.PayoutResult{Envelope: env, Outcome: facts.PayoutSucceeded}
	if env.EventName == EventPayoutFailed {
		r.Outcome = facts.PayoutFailed
	}
	if err := ids(&r.PayoutID, "payoutId", p.PayoutID, &r.WithdrawalID, "withdrawalId", p.WithdrawalID); err != nil {
		return err
	}
	if p.Attempts < 0 || p.Attempts > 1_000_000 {
		return facts.Invalid("attempts %d is out of range", p.Attempts)
	}
	r.Attempts = uint32(p.Attempts)
	var err error
	if r.ReasonCode, err = facts.Reason(p.ReasonCode, r.Outcome == facts.PayoutFailed); err != nil {
		return err
	}
	b.PayoutResults = append(b.PayoutResults, r)
	return nil
}

// ids validates (target, field, value) triples of required UUIDs.
func ids(args ...any) error {
	for i := 0; i+2 < len(args); i += 3 {
		id, err := facts.ID(args[i+1].(string), args[i+2].(string))
		if err != nil {
			return err
		}
		*args[i].(*string) = id
	}
	return nil
}
