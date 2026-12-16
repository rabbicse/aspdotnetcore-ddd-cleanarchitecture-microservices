package kafka_test

import (
	"testing"

	"github.com/twmb/franz-go/pkg/kgo"

	"github.com/rabbicse/aspdotnetcore-ddd-cleanarchitecture-microservices/microservices/Audit/internal/infrastructure/kafka"
)

func TestToMessageCopiesHeadersKeyAndPositionButNotThePayload(t *testing.T) {
	r := &kgo.Record{
		Topic:     "kyc.customers",
		Partition: 3,
		Offset:    17,
		Key:       []byte("customer-1"),
		Value:     []byte(`{"firstName":"Personal","lastName":"Data"}`),
		Headers: []kgo.RecordHeader{
			{Key: "event-name", Value: []byte("kyc.customer-created.v1")},
			{Key: "event-id", Value: []byte("first")},
			{Key: "event-id", Value: []byte("last")},
		},
	}

	m := kafka.ToMessage(r)

	if m.Key != "customer-1" {
		t.Errorf("Key = %q", m.Key)
	}
	if m.Position.Topic != "kyc.customers" || m.Position.Partition != 3 || m.Position.Offset != 17 {
		t.Errorf("Position = %+v", m.Position)
	}
	if m.Headers["event-name"] != "kyc.customer-created.v1" {
		t.Errorf("event-name = %q", m.Headers["event-name"])
	}
	if m.Headers["event-id"] != "last" {
		t.Errorf("event-id = %q, want the last value", m.Headers["event-id"])
	}
}
