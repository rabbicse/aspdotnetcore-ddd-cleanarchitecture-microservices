package kafka_test

import (
	"encoding/json"
	"io"
	"log/slog"
	"slices"
	"testing"

	"github.com/twmb/franz-go/pkg/kgo"
	"go.opentelemetry.io/otel/trace/noop"

	"github.com/rabbicse/aspdotnetcore-ddd-cleanarchitecture-microservices/microservices/Realtime/internal/kafka"
	"github.com/rabbicse/aspdotnetcore-ddd-cleanarchitecture-microservices/microservices/Realtime/internal/push"
)

const (
	customer = "6b1d5c1e-8a51-4c43-9d34-3a8f0f1b2c3d"
	wallet   = "1a2b3c4d-0000-4000-8000-00000000000a"
)

var quiet = slog.New(slog.NewTextHandler(io.Discard, nil))

func record(name, value string) *kgo.Record {
	return &kgo.Record{Topic: "kyc.customers", Key: []byte(customer), Value: []byte(value), Headers: []kgo.RecordHeader{
		{Key: "event-name", Value: []byte(name)},
		{Key: "event-id", Value: []byte("0193c1a2-7f3e-7c41-9d0a-5b2e8f1c4a77")},
		{Key: "occurred-on", Value: []byte("2026-12-16T09:30:00Z")},
	}}
}

func TestOwnerRecordsKeepOwnersAndTombstoneDeletes(t *testing.T) {
	out := kafka.OwnerRecords([]*kgo.Record{
		record("kyc.customer-created.v1", `{"customerId":"`+customer+`","firstName":"Ada","lastName":"L"}`),
		record("kyc.customer-verified.v1", `{"customerId":"`+customer+`","ownerId":"sub-1"}`),
		record("kyc.customer-verified.v1", `{"customerId":"`+customer+`","ownerId":null}`),
		record("kyc.customer-verified.v1", `broken`),
		record("kyc.customer-deleted.v1", `{"customerId":"`+customer+`"}`),
	}, "realtime.owners", quiet)

	if len(out) != 2 {
		t.Fatalf("records = %d", len(out))
	}
	var v kafka.OwnerRecord
	if err := json.Unmarshal(out[0].Value, &v); err != nil || v.OwnerID != "sub-1" || string(out[0].Key) != customer || out[0].Topic != "realtime.owners" {
		t.Fatalf("owner record = %s %s %v", out[0].Key, out[0].Value, err)
	}
	if out[1].Value != nil || string(out[1].Key) != customer {
		t.Fatalf("tombstone = %s %v", out[1].Key, out[1].Value)
	}
}

type recorder struct {
	keys [][]string
	sent []push.Notification
}

func (r *recorder) Publish(n push.Notification, keys []string) (int, int) {
	r.sent, r.keys = append(r.sent, n), append(r.keys, keys)
	return 1, 0
}

func TestDispatchLearnsTheOwnerThenRoutesWalletEventsToIt(t *testing.T) {
	owners := push.NewOwners()
	hub := &recorder{}

	kafka.Dispatch(kafka.ToMessage(record("kyc.customer-verified.v1", `{"customerId":"`+customer+`","ownerId":"sub-1"}`)), owners, hub, quiet, noop.Span{})
	kafka.Dispatch(kafka.ToMessage(record("wallet.opened.v1", `{"walletId":"`+wallet+`","customerId":"`+customer+`","currency":"BDT"}`)), owners, hub, quiet, noop.Span{})
	kafka.Dispatch(kafka.ToMessage(record("kyc.customer-deleted.v1", `{"customerId":"`+customer+`"}`)), owners, hub, quiet, noop.Span{})
	kafka.Dispatch(kafka.ToMessage(record("wallet.opened.v1", `{"walletId":"oops"}`)), owners, hub, quiet, noop.Span{})

	if len(hub.sent) != 2 {
		t.Fatalf("published %d", len(hub.sent))
	}
	if !slices.Contains(hub.keys[0], push.OwnerKey("sub-1")) || !slices.Contains(hub.keys[1], push.OwnerKey("sub-1")) {
		t.Fatalf("keys = %v", hub.keys)
	}
	if hub.sent[1].Type != "wallet.opened" || hub.sent[1].WalletID != wallet {
		t.Fatalf("sent = %+v", hub.sent[1])
	}
	if _, ok := owners.Owner(customer); ok {
		t.Fatal("deleted customer still has an owner")
	}
}
