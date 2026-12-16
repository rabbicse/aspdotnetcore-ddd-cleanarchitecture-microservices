//go:build integration

package kafka_test

import (
	"context"
	"io"
	"log/slog"
	"testing"
	"time"

	"github.com/twmb/franz-go/pkg/kgo"

	"github.com/rabbicse/aspdotnetcore-ddd-cleanarchitecture-microservices/microservices/Audit/internal/application"
	"github.com/rabbicse/aspdotnetcore-ddd-cleanarchitecture-microservices/microservices/Audit/internal/domain/audit"
	"github.com/rabbicse/aspdotnetcore-ddd-cleanarchitecture-microservices/microservices/Audit/internal/infrastructure/clickhouse"
	"github.com/rabbicse/aspdotnetcore-ddd-cleanarchitecture-microservices/microservices/Audit/internal/infrastructure/kafka"
	"github.com/rabbicse/aspdotnetcore-ddd-cleanarchitecture-microservices/microservices/Audit/internal/testsupport"
)

type auditEntry = audit.Entry

const (
	topic     = "kyc.customers"
	deadTopic = "audit.dlq"
	customer  = "6b1d5c1e-8a51-4c43-9d34-3a8f0f1b2c3d"
)

func record(eventID, name string) *kgo.Record {
	return &kgo.Record{
		Topic: topic,
		Key:   []byte(customer),
		// What KYC really sends; the audit trail must not store any of it.
		Value: []byte(`{"customerId":"` + customer + `","firstName":"Ada","lastName":"Lovelace","status":"Pending"}`),
		Headers: []kgo.RecordHeader{
			{Key: "event-id", Value: []byte(eventID)},
			{Key: "event-name", Value: []byte(name)},
			{Key: "occurred-on", Value: []byte("2026-12-16T09:30:00.1234567Z")},
			{Key: "traceparent", Value: []byte("00-4bf92f3577b34da6a3ce929d0e0e4736-00f067aa0ba902b7-01")},
		},
	}
}

func TestConsumerRecordsDeduplicatesAndDeadLetters(t *testing.T) {
	ctx := context.Background()
	brokers := testsupport.StartKafka(t)
	server := testsupport.StartClickHouse(t)

	writer, err := clickhouse.Open(ctx, server.Writer())
	if err != nil {
		t.Fatal(err)
	}
	defer writer.Close()
	if err := writer.Migrate(ctx); err != nil {
		t.Fatal(err)
	}

	producer, err := kgo.NewClient(kgo.SeedBrokers(brokers...), kgo.AllowAutoTopicCreation())
	if err != nil {
		t.Fatal(err)
	}
	defer producer.Close()

	created := "11111111-1111-4111-8111-111111111111"
	verified := "22222222-2222-4222-8222-222222222222"
	malformed := record("", "kyc.customer-created.v1") // no event id: can never be audited
	if err := producer.ProduceSync(ctx,
		record(created, "kyc.customer-created.v1"),
		record(created, "kyc.customer-created.v1"), // the outbox relay published it twice
		malformed,
		record(verified, "kyc.customer-verified.v1"),
	).FirstErr(); err != nil {
		t.Fatal(err)
	}

	runConsumer := func() (stop func()) {
		consumer, err := kafka.NewConsumer(kafka.Options{
			Brokers: brokers, ClientID: "audit-test", GroupID: "audit-trail", Topics: []string{topic},
			DeadLetterTopic: deadTopic, BatchSize: 100, MaxBackoff: time.Second,
		}, application.NewRecorder(writer, time.Now), slog.New(slog.NewTextHandler(io.Discard, nil)))
		if err != nil {
			t.Fatal(err)
		}
		if err := consumer.EnsureDeadLetterTopic(ctx); err != nil {
			t.Fatal(err)
		}

		runCtx, cancel := context.WithCancel(ctx)
		done := make(chan error, 1)
		go func() { done <- consumer.Run(runCtx) }()
		return func() {
			cancel()
			if err := <-done; err != nil {
				t.Errorf("Run: %v", err)
			}
			consumer.Close()
		}
	}

	stop := runConsumer()
	entries := waitForEntries(t, writer, 2)
	stop()

	if entries[0].EventID() != created && entries[1].EventID() != created {
		t.Errorf("created event missing: %v", entries)
	}
	for _, e := range entries {
		if e.SubjectID() != customer || e.TraceID() != "4bf92f3577b34da6a3ce929d0e0e4736" || e.Position().Topic != topic {
			t.Errorf("entry = %+v", e)
		}
	}

	dead := readOne(t, brokers, deadTopic)
	headers := map[string]string{}
	for _, h := range dead.Headers {
		headers[h.Key] = string(h.Value)
	}
	if headers["dlq-source-topic"] != topic || headers["dlq-consumer"] != "audit-trail" || headers["dlq-error"] == "" {
		t.Errorf("dead-letter headers = %v", headers)
	}
	if string(dead.Value) != string(malformed.Value) {
		t.Errorf("dead-lettered value changed")
	}

	// Offsets were committed: a restarted consumer neither re-dead-letters nor duplicates anything.
	stop = runConsumer()
	time.Sleep(3 * time.Second)
	stop()
	if got := find(t, writer); len(got) != 2 {
		t.Errorf("after restart: %d entries, want 2", len(got))
	}
}

func find(t *testing.T, store *clickhouse.Store) []auditEntry {
	t.Helper()
	items, err := store.Find(context.Background(), application.StoreQuery{SubjectID: customer, Limit: 10})
	if err != nil {
		t.Fatal(err)
	}
	return items
}

func waitForEntries(t *testing.T, store *clickhouse.Store, want int) []auditEntry {
	t.Helper()
	deadline := time.Now().Add(60 * time.Second)
	for {
		got := find(t, store)
		if len(got) >= want {
			if len(got) > want {
				t.Fatalf("entries = %d, want %d", len(got), want)
			}
			return got
		}
		if time.Now().After(deadline) {
			t.Fatalf("timed out: %d entries, want %d", len(got), want)
		}
		time.Sleep(500 * time.Millisecond)
	}
}

func readOne(t *testing.T, brokers []string, topic string) *kgo.Record {
	t.Helper()
	client, err := kgo.NewClient(kgo.SeedBrokers(brokers...), kgo.ConsumeTopics(topic),
		kgo.ConsumeResetOffset(kgo.NewOffset().AtStart()))
	if err != nil {
		t.Fatal(err)
	}
	defer client.Close()

	ctx, cancel := context.WithTimeout(context.Background(), 30*time.Second)
	defer cancel()
	for {
		fetches := client.PollFetches(ctx)
		if ctx.Err() != nil {
			t.Fatalf("no record on %s", topic)
		}
		if records := fetches.Records(); len(records) > 0 {
			if len(records) != 1 {
				t.Errorf("%s has %d records, want 1", topic, len(records))
			}
			return records[0]
		}
	}
}
