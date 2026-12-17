//go:build integration

package kafka_test

import (
	"context"
	"encoding/json"
	"testing"
	"time"

	"github.com/twmb/franz-go/pkg/kadm"
	"github.com/twmb/franz-go/pkg/kgo"

	"github.com/rabbicse/aspdotnetcore-ddd-cleanarchitecture-microservices/microservices/Realtime/internal/kafka"
	"github.com/rabbicse/aspdotnetcore-ddd-cleanarchitecture-microservices/microservices/Realtime/internal/push"
	"github.com/rabbicse/aspdotnetcore-ddd-cleanarchitecture-microservices/microservices/Realtime/internal/testsupport"
)

func event(topic, key, id, name, value string) *kgo.Record {
	return &kgo.Record{Topic: topic, Key: []byte(key), Value: []byte(value), Headers: []kgo.RecordHeader{
		{Key: "event-name", Value: []byte(name)},
		{Key: "event-id", Value: []byte(id)},
		{Key: "occurred-on", Value: []byte("2026-12-16T09:30:00Z")},
		{Key: "traceparent", Value: []byte("00-4bf92f3577b34da6a3ce929d0e0e4736-00f067aa0ba902b7-01")},
	}}
}

func eventually(t *testing.T, what string, cond func() bool) {
	t.Helper()
	deadline := time.Now().Add(30 * time.Second)
	for !cond() {
		if time.Now().After(deadline) {
			t.Fatalf("timed out waiting for %s", what)
		}
		time.Sleep(100 * time.Millisecond)
	}
}

// The whole pipeline on a real broker: the indexer writes the owner to the compacted topic, the dispatcher pushes a
// wallet event to the owner's connection, a fresh loader (a restart) rebuilds the owner from realtime.owners even
// though the dispatcher never saw the verification, and a deletion leaves a tombstone.
func TestOwnersSurviveARestartAndWalletEventsReachTheOwner(t *testing.T) {
	ctx, cancel := context.WithCancel(context.Background())
	defer cancel()
	brokers := testsupport.StartKafka(t)
	opts := kafka.Options{Brokers: brokers, ClientID: "realtime-test", GroupID: "realtime",
		CustomersTopic: "kyc.customers", WalletTopic: "wallet.events", OwnersTopic: "realtime.owners"}

	producer, err := kgo.NewClient(kgo.SeedBrokers(brokers...), kgo.AllowAutoTopicCreation())
	if err != nil {
		t.Fatal(err)
	}
	defer producer.Close()
	admin := kadm.NewClient(producer)
	if _, err := admin.CreateTopics(ctx, 3, 1, nil, opts.CustomersTopic, opts.WalletTopic); err != nil {
		t.Fatal(err)
	}
	if err := kafka.EnsureOwnersTopic(ctx, opts); err != nil {
		t.Fatal(err)
	}
	if err := kafka.EnsureOwnersTopic(ctx, opts); err != nil { // idempotent
		t.Fatal(err)
	}
	// A fresh broker can answer DescribeConfigs before it has applied the new topic, so ask until it has.
	compacted := func() (bool, error) {
		configs, err := admin.DescribeTopicConfigs(ctx, opts.OwnersTopic)
		if err != nil {
			return false, err
		}
		if len(configs) == 0 {
			return false, nil
		}
		if configs[0].Err != nil {
			return false, configs[0].Err
		}
		for _, c := range configs[0].Configs {
			if c.Key == "cleanup.policy" && c.Value != nil && *c.Value == "compact" {
				return true, nil
			}
		}
		return false, nil
	}
	for deadline := time.Now().Add(30 * time.Second); ; time.Sleep(200 * time.Millisecond) {
		ok, err := compacted()
		if ok {
			break
		}
		if time.Now().After(deadline) {
			t.Fatalf("realtime.owners is not compacted (last error: %v)", err)
		}
	}

	// Verified before Realtime runs: only the indexer (group, from the earliest offset) sees it.
	produce := func(r *kgo.Record) {
		t.Helper()
		if err := producer.ProduceSync(ctx, r).FirstErr(); err != nil {
			t.Fatal(err)
		}
	}
	produce(event(opts.CustomersTopic, customer, "11111111-1111-4111-8111-111111111111", "kyc.customer-created.v1",
		`{"customerId":"`+customer+`","firstName":"Ada","lastName":"Lovelace","status":"Pending"}`))
	produce(event(opts.CustomersTopic, customer, "22222222-2222-4222-8222-222222222222", "kyc.customer-verified.v1",
		`{"customerId":"`+customer+`","ownerId":"sub-ada"}`))

	indexer, err := kafka.NewIndexer(opts, quiet)
	if err != nil {
		t.Fatal(err)
	}
	defer indexer.Close()
	go func() { _ = indexer.Run(ctx) }()

	owners := push.NewOwners()
	loader, err := kafka.NewLoader(opts, owners, quiet)
	if err != nil {
		t.Fatal(err)
	}
	defer loader.Close()
	go func() { _ = loader.Run(ctx) }()
	eventually(t, "the loader to learn the owner from realtime.owners", func() bool {
		owner, ok := owners.Owner(customer)
		return ok && owner == "sub-ada" && loader.Ready()
	})

	hub := push.NewHub(push.Limits{SendBuffer: 8})
	client, _ := hub.Register("sub:sub-ada", []string{push.OwnerKey("sub-ada")})
	dispatcher, err := kafka.NewDispatcher(opts, owners, hub, quiet)
	if err != nil {
		t.Fatal(err)
	}
	defer dispatcher.Close()
	go func() { _ = dispatcher.Run(ctx) }()
	eventually(t, "the dispatcher to reach the broker", func() bool { return dispatcher.Ping(ctx) == nil })

	// The dispatcher starts at the end; keep producing until one push arrives (it may have joined after the first).
	var got push.Notification
	eventually(t, "a push for the top-up", func() bool {
		produce(event(opts.WalletTopic, wallet, "44444444-4444-4444-8444-444444444444", "wallet.topped-up.v1",
			`{"walletId":"`+wallet+`","customerId":"`+customer+`","topUpId":"6f708192-0000-4000-8000-000000000010","amount":150000,"currency":"BDT","balance":150000}`))
		select {
		case body := <-client.Send():
			return json.Unmarshal(body, &got) == nil
		case <-time.After(500 * time.Millisecond):
			return false
		}
	})
	if got.Type != "wallet.topped-up" || got.WalletID != wallet || got.Status != "Completed" {
		t.Fatalf("notification = %+v", got)
	}

	// Deleted: tombstone in realtime.owners; a restarted loader no longer knows the customer.
	produce(event(opts.CustomersTopic, customer, "33333333-3333-4333-8333-333333333333", "kyc.customer-deleted.v1",
		`{"customerId":"`+customer+`"}`))
	eventually(t, "the tombstone", func() bool { _, ok := owners.Owner(customer); return !ok })

	restarted := push.NewOwners()
	again, err := kafka.NewLoader(opts, restarted, quiet)
	if err != nil {
		t.Fatal(err)
	}
	defer again.Close()
	go func() { _ = again.Run(ctx) }()
	eventually(t, "the restarted loader to catch up", again.Ready)
	if _, ok := restarted.Owner(customer); ok {
		t.Fatal("a deleted customer came back after a restart")
	}
}
