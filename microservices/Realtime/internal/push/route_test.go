package push_test

import (
	"encoding/json"
	"errors"
	"slices"
	"strings"
	"testing"

	"github.com/rabbicse/aspdotnetcore-ddd-cleanarchitecture-microservices/microservices/Realtime/internal/push"
)

const (
	customer  = "6b1d5c1e-8a51-4c43-9d34-3a8f0f1b2c3d"
	recipient = "7c2e6d2f-9b62-4d54-8e45-4b9f1f2c3d4e"
	wallet    = "1a2b3c4d-0000-4000-8000-00000000000a"
	wallet2   = "1a2b3c4d-0000-4000-8000-00000000000b"
	transfer  = "2b3c4d5e-0000-4000-8000-000000000001"
	topUp     = "6f708192-0000-4000-8000-000000000010"
	withdraw  = "3c4d5e6f-0000-4000-8000-000000000002"
	eventID   = "0193c1a2-7f3e-7c41-9d0a-5b2e8f1c4a77"
	occurred  = "2026-12-16T09:30:00.1234567Z"
)

func message(name, value string) push.Message {
	return push.Message{
		Headers: map[string]string{push.HeaderEventName: name, push.HeaderEventID: eventID, push.HeaderOccurredOn: occurred},
		Value:   []byte(value),
	}
}

func TestDecodeMapsEveryPushedEvent(t *testing.T) {
	cases := []struct {
		name, payload, status string
		customers, wallets    []string
		check                 func(push.Notification) bool
	}{
		{push.CustomerVerified, `{"customerId":"` + customer + `","ownerId":"sub-1"}`, "Verified", []string{customer}, nil,
			func(n push.Notification) bool { return n.CustomerID == customer }},
		{push.CustomerRejected, `{"customerId":"` + customer + `"}`, "Rejected", []string{customer}, nil,
			func(n push.Notification) bool { return n.CustomerID == customer }},
		{push.WalletOpened, `{"walletId":"` + wallet + `","customerId":"` + customer + `","currency":"BDT"}`, "Opened",
			[]string{customer}, []string{wallet}, func(n push.Notification) bool { return n.WalletID == wallet }},
		{push.WalletToppedUp, `{"walletId":"` + wallet + `","customerId":"` + customer + `","topUpId":"` + topUp + `","amount":150000,"currency":"BDT","balance":150000}`,
			"Completed", []string{customer}, []string{wallet}, func(n push.Notification) bool { return n.TopUpID == topUp }},
		{push.TopUpDeclined, `{"walletId":"` + wallet + `","customerId":"` + customer + `","topUpId":"` + topUp + `","amount":150000,"currency":"BDT","reasonCode":"card-declined"}`,
			"Declined", []string{customer}, []string{wallet}, func(n push.Notification) bool { return n.TopUpID == topUp }},
		{push.TransferCompleted, `{"transferId":"` + transfer + `","senderWalletId":"` + wallet + `","senderCustomerId":"` + customer +
			`","recipientWalletId":"` + wallet2 + `","recipientCustomerId":"` + recipient + `","amount":5,"currency":"BDT"}`,
			"Completed", []string{customer, recipient}, []string{wallet, wallet2},
			func(n push.Notification) bool { return n.TransferID == transfer && n.RecipientWalletID == wallet2 }},
		{push.TransferRejected, `{"transferId":"` + transfer + `","senderWalletId":"` + wallet + `","senderCustomerId":"` + customer +
			`","amount":5,"currency":"BDT","reasonCode":"amount-over-limit"}`, "Rejected", []string{customer}, []string{wallet},
			func(n push.Notification) bool { return n.TransferID == transfer && n.SenderWalletID == wallet }},
		{push.WithdrawalComplete, `{"withdrawalId":"` + withdraw + `","walletId":"` + wallet + `","customerId":"` + customer + `","amount":5,"currency":"BDT"}`,
			"Completed", []string{customer}, []string{wallet}, func(n push.Notification) bool { return n.WithdrawalID == withdraw }},
		{push.WithdrawalFailed, `{"withdrawalId":"` + withdraw + `","walletId":"` + wallet + `","customerId":"` + customer + `","amount":5,"currency":"BDT","reasonCode":"bank-declined"}`,
			"Failed", []string{customer}, []string{wallet}, func(n push.Notification) bool { return n.WithdrawalID == withdraw }},
	}
	for _, c := range cases {
		d, err := push.Decode(message(c.name, c.payload))
		if err != nil || d.Push == nil {
			t.Fatalf("%s: %v %+v", c.name, err, d)
		}
		n := d.Push.Notification
		if n.Event != c.name || n.Type != strings.TrimSuffix(c.name, ".v1") || n.EventID != eventID || n.OccurredOn != occurred ||
			n.Status != c.status || !c.check(n) {
			t.Errorf("%s: notification %+v", c.name, n)
		}
		if !slices.Equal(d.Push.Customers, c.customers) || !slices.Equal(d.Push.Wallets, c.wallets) {
			t.Errorf("%s: routed to %v %v", c.name, d.Push.Customers, d.Push.Wallets)
		}
	}
}

func TestNotificationsCarryIdsAndStatusesOnly(t *testing.T) {
	d, err := push.Decode(message(push.CustomerVerified, `{"customerId":"`+customer+`","ownerId":"sub-secret","firstName":"Ada"}`))
	if err != nil {
		t.Fatal(err)
	}
	body, _ := json.Marshal(d.Push.Notification)
	for _, forbidden := range []string{"sub-secret", "Ada", "owner"} {
		if strings.Contains(string(body), forbidden) {
			t.Errorf("notification %s contains %q", body, forbidden)
		}
	}
	if d.Owner == nil || d.Owner.OwnerID != "sub-secret" || d.Owner.CustomerID != customer {
		t.Fatalf("owner change = %+v", d.Owner)
	}

	d, _ = push.Decode(message(push.WalletToppedUp, `{"walletId":"`+wallet+`","customerId":"`+customer+`","topUpId":"`+topUp+`","amount":150000,"balance":987654}`))
	body, _ = json.Marshal(d.Push.Notification)
	if strings.Contains(string(body), "150000") || strings.Contains(string(body), "987654") {
		t.Errorf("amounts leaked: %s", body)
	}
}

func TestDecodeOwnerChanges(t *testing.T) {
	d, _ := push.Decode(message(push.CustomerVerified, `{"customerId":"`+customer+`","ownerId":null}`))
	if d.Owner != nil || d.Push == nil {
		t.Errorf("verified without owner: %+v", d)
	}
	d, _ = push.Decode(message(push.CustomerDeleted, `{"customerId":"`+customer+`"}`))
	if d.Push != nil || d.Owner == nil || d.Owner.OwnerID != "" {
		t.Errorf("deleted: %+v", d)
	}
}

func TestDecodeSkipsOtherEventsAndRefusesBrokenOnes(t *testing.T) {
	for _, name := range []string{"kyc.customer-created.v1", "kyc.customer-updated.v1", "wallet.opened.v2", ""} {
		d, err := push.Decode(message(name, `{"customerId":"`+customer+`","firstName":"Ada"}`))
		if err != nil || d.Push != nil || d.Owner != nil {
			t.Errorf("%q: %+v %v", name, d, err)
		}
	}
	broken := []push.Message{
		message(push.WalletOpened, `{"walletId":"nope","customerId":"`+customer+`"}`),
		message(push.WalletOpened, `not json`),
		{Headers: map[string]string{push.HeaderEventName: push.WalletOpened}, Value: []byte(`{}`)},
	}
	for _, m := range broken {
		if _, err := push.Decode(m); !errors.Is(err, push.ErrInvalid) {
			t.Errorf("%s: err = %v", m.Value, err)
		}
	}
}

func TestKeysIncludeKnownOwners(t *testing.T) {
	owners := push.NewOwners()
	owners.Apply(push.OwnerChange{CustomerID: strings.ToUpper(customer), OwnerID: "sub-1"})
	r := push.Routed{Customers: []string{customer, recipient}, Wallets: []string{wallet}}
	keys := r.Keys(owners)
	want := []string{push.KeyAll, push.CustomerKey(customer), push.OwnerKey("sub-1"), push.CustomerKey(recipient), push.WalletKey(wallet)}
	if !slices.Equal(keys, want) {
		t.Fatalf("keys = %v, want %v", keys, want)
	}
	owners.Apply(push.OwnerChange{CustomerID: customer})
	if _, ok := owners.Owner(customer); ok || owners.Len() != 0 {
		t.Fatal("owner not forgotten")
	}
}
