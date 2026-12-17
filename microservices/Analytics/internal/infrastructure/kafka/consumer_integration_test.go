//go:build integration

package kafka_test

import (
	"context"
	"io"
	"log/slog"
	"strings"
	"testing"
	"time"

	"github.com/twmb/franz-go/pkg/kgo"

	"github.com/rabbicse/aspdotnetcore-ddd-cleanarchitecture-microservices/microservices/Analytics/internal/application"
	"github.com/rabbicse/aspdotnetcore-ddd-cleanarchitecture-microservices/microservices/Analytics/internal/infrastructure/clickhouse"
	"github.com/rabbicse/aspdotnetcore-ddd-cleanarchitecture-microservices/microservices/Analytics/internal/infrastructure/kafka"
	"github.com/rabbicse/aspdotnetcore-ddd-cleanarchitecture-microservices/microservices/Analytics/internal/testsupport"
)

const (
	deadTopic = "analytics.dlq"
	customer  = "6b1d5c1e-8a51-4c43-9d34-3a8f0f1b2c3d"
	wallet    = "1a2b3c4d-0000-4000-8000-00000000000a"
	topUp     = "6f708192-0000-4000-8000-000000000010"
)

func record(topic, key, eventID, name, occurred, value string) *kgo.Record {
	return &kgo.Record{
		Topic: topic,
		Key:   []byte(key),
		Value: []byte(value),
		Headers: []kgo.RecordHeader{
			{Key: "event-id", Value: []byte(eventID)},
			{Key: "event-name", Value: []byte(name)},
			{Key: "occurred-on", Value: []byte(occurred)},
			{Key: "traceparent", Value: []byte("00-4bf92f3577b34da6a3ce929d0e0e4736-00f067aa0ba902b7-01")},
		},
	}
}

func TestConsumerStoresFactsWithoutPersonalDataDeduplicatesAndDeadLetters(t *testing.T) {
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
	reader, err := clickhouse.Open(ctx, server.Reader())
	if err != nil {
		t.Fatal(err)
	}
	defer reader.Close()

	producer, err := kgo.NewClient(kgo.SeedBrokers(brokers...), kgo.AllowAutoTopicCreation())
	if err != nil {
		t.Fatal(err)
	}
	defer producer.Close()

	today := time.Now().UTC().Format("2006-01-02")
	at := func(clock string) string { return today + "T" + clock + "Z" }
	created := record("kyc.customers", customer, "11111111-1111-4111-8111-111111111111", "kyc.customer-created.v1", at("09:00:00.1234567"),
		`{"customerId":"`+customer+`","firstName":"Ada","lastName":"Lovelace","status":"Pending","eventId":"x","occurredOnUtc":"y"}`)
	verified := record("kyc.customers", customer, "22222222-2222-4222-8222-222222222222", "kyc.customer-verified.v1", at("09:00:05"),
		`{"customerId":"`+customer+`","ownerId":"chabi-sub-of-ada"}`)
	opened := record("wallet.events", wallet, "33333333-3333-4333-8333-333333333333", "wallet.opened.v1", at("09:00:06"),
		`{"walletId":"`+wallet+`","customerId":"`+customer+`","currency":"BDT"}`)
	toppedUp := record("wallet.events", wallet, "44444444-4444-4444-8444-444444444444", "wallet.topped-up.v1", at("09:01:00"),
		`{"walletId":"`+wallet+`","customerId":"`+customer+`","topUpId":"`+topUp+`","amount":150000,"currency":"BDT","balance":150000}`)
	unknown := record("kyc.customers", customer, "55555555-5555-4555-8555-555555555555", "kyc.customer-archived.v1", at("09:02:00"), `{}`)
	malformed := record("wallet.events", wallet, "66666666-6666-4666-8666-666666666666", "wallet.topped-up.v1", at("09:03:00"),
		`{"walletId":"`+wallet+`","amount":"lots"}`)

	if err := producer.ProduceSync(ctx,
		created, created, // the outbox relay published it twice
		verified, opened, toppedUp, toppedUp, unknown, malformed,
	).FirstErr(); err != nil {
		t.Fatal(err)
	}

	runConsumer := func() (stop func()) {
		consumer, err := kafka.NewConsumer(kafka.Options{
			Brokers: brokers, ClientID: "analytics-test", GroupID: "analytics",
			Topics:          []string{"kyc.customers", "wallet.events"},
			DeadLetterTopic: deadTopic, BatchSize: 100, MaxBackoff: time.Second,
		}, application.NewIngestor(writer, time.Now), slog.New(slog.NewTextHandler(io.Discard, nil)))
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
	waitForRows(t, server, "SELECT count() FROM analytics.wallet_operations FINAL", 2)
	waitForRows(t, server, "SELECT count() FROM analytics.customer_events FINAL", 2)
	stop()

	// Nothing personal in any fact: not the name, not the owner id.
	conn := server.Conn(t, "analytics_reader")
	for _, table := range []string{"customer_events", "wallet_operations"} {
		rows, err := conn.Query(ctx, "SELECT formatRow('CSV', *) FROM analytics."+table)
		if err != nil {
			t.Fatal(err)
		}
		for rows.Next() {
			var line string
			if err := rows.Scan(&line); err != nil {
				t.Fatal(err)
			}
			for _, secret := range []string{"Ada", "Lovelace", "chabi-sub"} {
				if strings.Contains(line, secret) {
					t.Errorf("%s holds %q: %s", table, secret, line)
				}
			}
		}
		rows.Close()
	}

	// The aggregates: one customer verified, one wallet, one top-up of 1,500 BDT (the duplicate counted once).
	server.Refresh(t)
	queries := application.NewQueries(reader, time.Now)
	overview, err := queries.Overview(ctx, application.RangeRequest{})
	if err != nil {
		t.Fatal(err)
	}
	if overview.Customers.Registered != 1 || overview.Customers.Verified != 1 || overview.WalletsOpened != 1 ||
		len(overview.TopUps) != 1 || overview.TopUps[0].Count != 1 || overview.TopUps[0].Amount != 150000 {
		t.Errorf("overview = %+v", overview)
	}

	// Only the malformed message was dead-lettered (the unknown event was skipped).
	dead := readOne(t, brokers, deadTopic)
	headers := map[string]string{}
	for _, h := range dead.Headers {
		headers[h.Key] = string(h.Value)
	}
	if headers["dlq-source-topic"] != "wallet.events" || headers["dlq-consumer"] != "analytics" ||
		headers["dlq-error-type"] != "analytics.invalid-event" || headers["event-id"] != "66666666-6666-4666-8666-666666666666" {
		t.Errorf("dead-letter headers = %v", headers)
	}

	// Offsets were committed: a restarted consumer neither re-dead-letters nor duplicates anything.
	stop = runConsumer()
	time.Sleep(3 * time.Second)
	stop()
	if n := count(t, server, "SELECT count() FROM analytics.wallet_operations FINAL"); n != 2 {
		t.Errorf("after restart: %d wallet operations, want 2", n)
	}
	readOne(t, brokers, deadTopic) // still exactly one
}

func count(t *testing.T, server testsupport.ClickHouse, sql string) uint64 {
	t.Helper()
	var n uint64
	if err := server.Conn(t, "analytics_reader").QueryRow(context.Background(), sql).Scan(&n); err != nil {
		t.Fatal(err)
	}
	return n
}

func waitForRows(t *testing.T, server testsupport.ClickHouse, sql string, want uint64) {
	t.Helper()
	deadline := time.Now().Add(60 * time.Second)
	for {
		got := count(t, server, sql)
		if got == want {
			return
		}
		if got > want {
			t.Fatalf("%s = %d, want %d", sql, got, want)
		}
		if time.Now().After(deadline) {
			t.Fatalf("timed out: %s = %d, want %d", sql, got, want)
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
	var got []*kgo.Record
	for {
		fetches := client.PollFetches(ctx)
		got = append(got, fetches.Records()...)
		if len(got) > 0 {
			// Give a second copy a moment to show up before deciding there is only one.
			more, stop := context.WithTimeout(context.Background(), 2*time.Second)
			got = append(got, client.PollFetches(more).Records()...)
			stop()
			if len(got) != 1 {
				t.Errorf("%s has %d records, want 1", topic, len(got))
			}
			return got[0]
		}
		if ctx.Err() != nil {
			t.Fatalf("no record on %s", topic)
		}
	}
}
