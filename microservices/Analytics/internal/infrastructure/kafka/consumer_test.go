package kafka_test

import (
	"testing"

	"github.com/twmb/franz-go/pkg/kgo"

	"github.com/rabbicse/aspdotnetcore-ddd-cleanarchitecture-microservices/microservices/Analytics/internal/infrastructure/kafka"
)

func TestToMessageCopiesHeadersKeyValueAndPosition(t *testing.T) {
	r := &kgo.Record{
		Topic:     "wallet.events",
		Partition: 2,
		Offset:    17,
		Key:       []byte("wallet-1"),
		Value:     []byte(`{"walletId":"w"}`),
		Headers: []kgo.RecordHeader{
			{Key: "event-name", Value: []byte("wallet.opened.v1")},
			{Key: "event-id", Value: []byte("first")},
			{Key: "event-id", Value: []byte("last")},
		},
	}

	m := kafka.ToMessage(r)

	if m.Key != "wallet-1" || string(m.Value) != `{"walletId":"w"}` {
		t.Errorf("Key = %q, Value = %q", m.Key, m.Value)
	}
	if m.Position.Topic != "wallet.events" || m.Position.Partition != 2 || m.Position.Offset != 17 {
		t.Errorf("Position = %+v", m.Position)
	}
	if m.Headers["event-id"] != "last" {
		t.Errorf("event-id = %q, want the last value (as Mehedi.EventBus.Kafka)", m.Headers["event-id"])
	}
}
