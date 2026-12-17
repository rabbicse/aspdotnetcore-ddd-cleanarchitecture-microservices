package push

import (
	"strings"
	"sync"
)

// Owners maps a customer id to its owner, the Chabi subject (`sub`) that registered the customer. It is filled from
// `kyc.customer-verified.v1` (the only event that carries `ownerId`), emptied by `kyc.customer-deleted.v1`, and
// rebuilt on start from the compacted topic realtime.owners (see the README).
type Owners struct {
	mu     sync.RWMutex
	owners map[string]string
}

// NewOwners returns an empty index.
func NewOwners() *Owners { return &Owners{owners: map[string]string{}} }

// Owner returns the customer's owner.
func (o *Owners) Owner(customerID string) (string, bool) {
	o.mu.RLock()
	defer o.mu.RUnlock()
	owner, ok := o.owners[strings.ToLower(customerID)]
	return owner, ok
}

// Apply records a change: an owner, or (empty owner) forgetting the customer.
func (o *Owners) Apply(c OwnerChange) {
	o.mu.Lock()
	defer o.mu.Unlock()
	id := strings.ToLower(c.CustomerID)
	if c.OwnerID == "" {
		delete(o.owners, id)
		return
	}
	o.owners[id] = c.OwnerID
}

// Len is the number of customers with a known owner.
func (o *Owners) Len() int {
	o.mu.RLock()
	defer o.mu.RUnlock()
	return len(o.owners)
}

// Subscription keys. A connection subscribes to one or more; a notification is published under all that apply.
const (
	// KeyAll receives everything: operators with the realtime:read permission, or a development client without a
	// filter while auth is off.
	KeyAll = "*"
)

// OwnerKey is the key of a signed-in user's own notifications.
func OwnerKey(sub string) string { return "owner:" + sub }

// CustomerKey is the key of one customer's notifications (auth off, or an operator's filter).
func CustomerKey(id string) string { return "customer:" + strings.ToLower(id) }

// WalletKey is the key of one wallet's notifications (auth off, or an operator's filter).
func WalletKey(id string) string { return "wallet:" + strings.ToLower(id) }

// Keys are the subscription keys a routed notification is published under: everything, each customer, each customer's
// owner when the index knows it, and each wallet.
func (r Routed) Keys(owners *Owners) []string {
	keys := []string{KeyAll}
	for _, c := range r.Customers {
		keys = append(keys, CustomerKey(c))
		if owner, ok := owners.Owner(c); ok {
			keys = append(keys, OwnerKey(owner))
		}
	}
	for _, w := range r.Wallets {
		keys = append(keys, WalletKey(w))
	}
	return keys
}
