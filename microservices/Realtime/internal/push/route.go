// Package push turns integration events into small notifications and fans them out to the connections that may see
// them. It knows nothing about Kafka or WebSockets.
package push

import (
	"encoding/json"
	"errors"
	"fmt"
	"strings"
)

// Event headers (docs/events.md).
const (
	HeaderEventName  = "event-name"
	HeaderEventID    = "event-id"
	HeaderOccurredOn = "occurred-on"
)

// Event names Realtime reads. Everything else on the topics is skipped.
const (
	CustomerVerified   = "kyc.customer-verified.v1"
	CustomerRejected   = "kyc.customer-rejected.v1"
	CustomerDeleted    = "kyc.customer-deleted.v1"
	WalletOpened       = "wallet.opened.v1"
	WalletToppedUp     = "wallet.topped-up.v1"
	TopUpDeclined      = "wallet.top-up-declined.v1"
	TransferCompleted  = "wallet.transfer-completed.v1"
	TransferRejected   = "wallet.transfer-rejected.v1"
	WithdrawalComplete = "wallet.withdrawal-completed.v1"
	WithdrawalFailed   = "wallet.withdrawal-failed.v1"
)

// Message is one integration event as read from Kafka.
type Message struct {
	Topic   string
	Key     string
	Headers map[string]string
	Value   []byte
}

// Notification is what a client receives: what happened to which resource, never how much or to whom. Ids and
// statuses only (no amounts, names, owner ids, reason texts); the client re-reads the resource through the API.
type Notification struct {
	Type              string `json:"type"`  // the event name without its version, e.g. "wallet.topped-up"
	Event             string `json:"event"` // the wire name, e.g. "wallet.topped-up.v1"
	EventID           string `json:"eventId"`
	OccurredOn        string `json:"occurredOn"`
	Status            string `json:"status"`
	CustomerID        string `json:"customerId,omitempty"`
	WalletID          string `json:"walletId,omitempty"`
	TopUpID           string `json:"topUpId,omitempty"`
	TransferID        string `json:"transferId,omitempty"`
	SenderWalletID    string `json:"senderWalletId,omitempty"`
	RecipientWalletID string `json:"recipientWalletId,omitempty"`
	WithdrawalID      string `json:"withdrawalId,omitempty"`
}

// Routed is a notification and whom it concerns.
type Routed struct {
	Notification Notification
	// Customers the event is about; each one's owner (if known) receives it.
	Customers []string
	// Wallets the event is about (for subscriptions by wallet id, auth off).
	Wallets []string
}

// OwnerChange is what an event says about the customer → owner index.
type OwnerChange struct {
	CustomerID string
	OwnerID    string // empty: forget the customer
}

// Decoded is the result of reading one event.
type Decoded struct {
	// Push is set when the event is pushed to clients.
	Push *Routed
	// Owner is set when the event changes the owner index (verified with an owner, deleted).
	Owner *OwnerChange
}

// ErrInvalid marks an event that breaks the contract (bad headers or ids). Realtime skips it: it is a fan-out, the
// owning consumers dead-letter such messages.
var ErrInvalid = errors.New("invalid event")

// payload holds the only fields Realtime decodes: ids. Names, amounts, references and reason codes have no field, so
// they are never read. ownerId is read for the index only and never sent to a client.
type payload struct {
	CustomerID          string  `json:"customerId"`
	OwnerID             *string `json:"ownerId"`
	WalletID            string  `json:"walletId"`
	TopUpID             string  `json:"topUpId"`
	TransferID          string  `json:"transferId"`
	SenderWalletID      string  `json:"senderWalletId"`
	SenderCustomerID    string  `json:"senderCustomerId"`
	RecipientWalletID   string  `json:"recipientWalletId"`
	RecipientCustomerID string  `json:"recipientCustomerId"`
	WithdrawalID        string  `json:"withdrawalId"`
}

// Decode reads an event. It returns a zero Decoded for an event Realtime does not use, and ErrInvalid (wrapped) for
// one that breaks the contract.
func Decode(m Message) (Decoded, error) {
	name := m.Headers[HeaderEventName]
	if !known(name) {
		return Decoded{}, nil
	}
	id, occurred := m.Headers[HeaderEventID], m.Headers[HeaderOccurredOn]
	if !IsUUID(id) || occurred == "" || len(occurred) > 40 {
		return Decoded{}, fmt.Errorf("%w: %s without a valid event-id or occurred-on", ErrInvalid, name)
	}

	var p payload
	if err := json.Unmarshal(m.Value, &p); err != nil {
		return Decoded{}, fmt.Errorf("%w: %s payload: %v", ErrInvalid, name, err)
	}

	n := Notification{Type: strings.TrimSuffix(name, ".v1"), Event: name, EventID: strings.ToLower(id), OccurredOn: occurred}
	var d Decoded
	var err error
	switch name {
	case CustomerVerified:
		err = ids(p.CustomerID)
		n.Status, n.CustomerID = "Verified", p.CustomerID
		d.Push = &Routed{Notification: n, Customers: []string{p.CustomerID}}
		if err == nil && p.OwnerID != nil && strings.TrimSpace(*p.OwnerID) != "" {
			if len(*p.OwnerID) > 200 {
				return Decoded{}, fmt.Errorf("%w: %s ownerId is too long", ErrInvalid, name)
			}
			d.Owner = &OwnerChange{CustomerID: p.CustomerID, OwnerID: *p.OwnerID}
		}
	case CustomerRejected:
		err = ids(p.CustomerID)
		n.Status, n.CustomerID = "Rejected", p.CustomerID
		d.Push = &Routed{Notification: n, Customers: []string{p.CustomerID}}
	case CustomerDeleted:
		err = ids(p.CustomerID)
		d.Owner = &OwnerChange{CustomerID: p.CustomerID}
	case WalletOpened:
		err = ids(p.WalletID, p.CustomerID)
		n.Status, n.WalletID, n.CustomerID = "Opened", p.WalletID, p.CustomerID
		d.Push = &Routed{Notification: n, Customers: []string{p.CustomerID}, Wallets: []string{p.WalletID}}
	case WalletToppedUp:
		err = ids(p.WalletID, p.CustomerID, p.TopUpID)
		n.Status, n.WalletID, n.CustomerID, n.TopUpID = "Completed", p.WalletID, p.CustomerID, p.TopUpID
		d.Push = &Routed{Notification: n, Customers: []string{p.CustomerID}, Wallets: []string{p.WalletID}}
	case TopUpDeclined:
		err = ids(p.WalletID, p.CustomerID, p.TopUpID)
		n.Status, n.WalletID, n.CustomerID, n.TopUpID = "Declined", p.WalletID, p.CustomerID, p.TopUpID
		d.Push = &Routed{Notification: n, Customers: []string{p.CustomerID}, Wallets: []string{p.WalletID}}
	case TransferCompleted:
		err = ids(p.TransferID, p.SenderWalletID, p.SenderCustomerID, p.RecipientWalletID, p.RecipientCustomerID)
		n.Status, n.TransferID, n.SenderWalletID, n.RecipientWalletID = "Completed", p.TransferID, p.SenderWalletID, p.RecipientWalletID
		d.Push = &Routed{Notification: n,
			Customers: []string{p.SenderCustomerID, p.RecipientCustomerID},
			Wallets:   []string{p.SenderWalletID, p.RecipientWalletID}}
	case TransferRejected:
		err = ids(p.TransferID, p.SenderWalletID, p.SenderCustomerID)
		n.Status, n.TransferID, n.SenderWalletID = "Rejected", p.TransferID, p.SenderWalletID
		d.Push = &Routed{Notification: n, Customers: []string{p.SenderCustomerID}, Wallets: []string{p.SenderWalletID}}
	case WithdrawalComplete, WithdrawalFailed:
		err = ids(p.WithdrawalID, p.WalletID, p.CustomerID)
		n.Status = "Completed"
		if name == WithdrawalFailed {
			n.Status = "Failed"
		}
		n.WithdrawalID, n.WalletID, n.CustomerID = p.WithdrawalID, p.WalletID, p.CustomerID
		d.Push = &Routed{Notification: n, Customers: []string{p.CustomerID}, Wallets: []string{p.WalletID}}
	}
	if err != nil {
		return Decoded{}, fmt.Errorf("%w: %s: %v", ErrInvalid, name, err)
	}
	return d, nil
}

func known(name string) bool {
	switch name {
	case CustomerVerified, CustomerRejected, CustomerDeleted, WalletOpened, WalletToppedUp, TopUpDeclined, TransferCompleted,
		TransferRejected, WithdrawalComplete, WithdrawalFailed:
		return true
	}
	return false
}

func ids(values ...string) error {
	for _, v := range values {
		if !IsUUID(v) {
			return fmt.Errorf("%q is not a UUID", v)
		}
	}
	return nil
}

// IsUUID reports whether s is a UUID in the canonical 8-4-4-4-12 hex form (either case).
func IsUUID(s string) bool {
	if len(s) != 36 {
		return false
	}
	for i := 0; i < len(s); i++ {
		c := s[i]
		switch i {
		case 8, 13, 18, 23:
			if c != '-' {
				return false
			}
		default:
			if !(c >= '0' && c <= '9' || c >= 'a' && c <= 'f' || c >= 'A' && c <= 'F') {
				return false
			}
		}
	}
	return true
}
