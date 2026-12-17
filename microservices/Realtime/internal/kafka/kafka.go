// Package kafka holds Realtime's three Kafka readers:
//
//   - Indexer (consumer group "realtime", kyc.customers from the earliest offset): writes each customer's owner, taken
//     from kyc.customer-verified.v1, to the compacted topic realtime.owners (a tombstone on kyc.customer-deleted.v1),
//     then commits. At least once; the writes are idempotent (same key, same value).
//   - Loader (no group, realtime.owners from the start, every replica): rebuilds the in-memory customer -> owner index
//     on start and keeps it current. The service is ready once it has caught up.
//   - Dispatcher (no group, kyc.customers and wallet.events from the end, every replica): turns events into
//     notifications and publishes them to the hub. Each replica reads every partition, so it reaches the connections
//     it holds; nothing is committed, because a notification nobody was connected for is not worth replaying.
package kafka

import (
	"context"
	"errors"
	"fmt"
	"log/slog"
	"time"

	"github.com/twmb/franz-go/pkg/kadm"
	"github.com/twmb/franz-go/pkg/kerr"
	"github.com/twmb/franz-go/pkg/kgo"

	"github.com/rabbicse/aspdotnetcore-ddd-cleanarchitecture-microservices/microservices/Realtime/internal/push"
)

// Options name the brokers and topics.
type Options struct {
	Brokers        []string
	ClientID       string
	GroupID        string
	CustomersTopic string
	WalletTopic    string
	OwnersTopic    string
}

func (o Options) validate() error {
	if len(o.Brokers) == 0 || o.GroupID == "" || o.CustomersTopic == "" || o.WalletTopic == "" || o.OwnersTopic == "" {
		return errors.New("kafka: brokers, group id and the three topics are required")
	}
	return nil
}

// ToMessage converts a record. Header values are UTF-8; when a header repeats, the last value wins.
func ToMessage(r *kgo.Record) push.Message {
	headers := make(map[string]string, len(r.Headers))
	for _, h := range r.Headers {
		headers[h.Key] = string(h.Value)
	}
	return push.Message{Topic: r.Topic, Key: string(r.Key), Headers: headers, Value: r.Value}
}

// EnsureOwnersTopic creates realtime.owners (compacted, kept forever) when it does not exist. Compose creates it up
// front with kafka-init; this covers a bare broker (tests, a new environment).
func EnsureOwnersTopic(ctx context.Context, opts Options) error {
	client, err := kgo.NewClient(kgo.SeedBrokers(opts.Brokers...), kgo.ClientID(opts.ClientID+"-admin"))
	if err != nil {
		return err
	}
	defer client.Close()

	compact, forever := "compact", "-1"
	responses, err := kadm.NewClient(client).CreateTopics(ctx, 3, -1,
		map[string]*string{"cleanup.policy": &compact, "retention.ms": &forever}, opts.OwnersTopic)
	if err != nil {
		return fmt.Errorf("create topic %s: %w", opts.OwnersTopic, err)
	}
	for _, r := range responses {
		if r.Err != nil && !errors.Is(r.Err, kerr.TopicAlreadyExists) {
			return fmt.Errorf("create topic %s: %w", r.Topic, r.Err)
		}
	}
	return nil
}

// sleep waits d or until ctx ends.
func sleep(ctx context.Context, d time.Duration) error {
	select {
	case <-ctx.Done():
		return ctx.Err()
	case <-time.After(d):
		return nil
	}
}

func logFetchErrors(log *slog.Logger, fetches kgo.Fetches) {
	fetches.EachError(func(topic string, partition int32, err error) {
		if !errors.Is(err, context.Canceled) && !errors.Is(err, context.DeadlineExceeded) {
			log.Warn("fetch failed", "topic", topic, "partition", partition, "error", err)
		}
	})
}
