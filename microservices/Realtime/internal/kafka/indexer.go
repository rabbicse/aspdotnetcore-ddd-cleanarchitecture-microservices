package kafka

import (
	"context"
	"encoding/json"
	"errors"
	"fmt"
	"log/slog"
	"time"

	"github.com/twmb/franz-go/pkg/kgo"

	"github.com/rabbicse/aspdotnetcore-ddd-cleanarchitecture-microservices/microservices/Realtime/internal/push"
)

// OwnerRecord is the value of a realtime.owners record (key: the customer id). A tombstone (null value) forgets the
// customer.
type OwnerRecord struct {
	OwnerID string `json:"ownerId"`
}

// Indexer keeps realtime.owners in step with kyc.customers.
type Indexer struct {
	client *kgo.Client
	opts   Options
	log    *slog.Logger
}

// NewIndexer creates the client (consumer group opts.GroupID). A new group starts at the earliest retained offset.
func NewIndexer(opts Options, log *slog.Logger) (*Indexer, error) {
	if err := opts.validate(); err != nil {
		return nil, err
	}
	client, err := kgo.NewClient(
		kgo.SeedBrokers(opts.Brokers...),
		kgo.ClientID(opts.ClientID+"-indexer"),
		kgo.ConsumerGroup(opts.GroupID),
		kgo.ConsumeTopics(opts.CustomersTopic),
		kgo.ConsumeResetOffset(kgo.NewOffset().AtStart()),
		kgo.DisableAutoCommit(),
		kgo.FetchMaxWait(500*time.Millisecond),
		kgo.RequiredAcks(kgo.AllISRAcks()),
	)
	if err != nil {
		return nil, fmt.Errorf("kafka client: %w", err)
	}
	return &Indexer{client: client, opts: opts, log: log}, nil
}

// Close leaves the group.
func (i *Indexer) Close() { i.client.Close() }

// Run indexes until ctx ends.
func (i *Indexer) Run(ctx context.Context) error {
	i.log.Info("owner indexer started", "group", i.opts.GroupID, "from", i.opts.CustomersTopic, "to", i.opts.OwnersTopic)
	for {
		fetches := i.client.PollRecords(ctx, 500)
		if fetches.IsClientClosed() || ctx.Err() != nil {
			return nil
		}
		logFetchErrors(i.log, fetches)
		records := fetches.Records()
		if len(records) == 0 {
			continue
		}

		out := OwnerRecords(records, i.opts.OwnersTopic, i.log)
		if err := i.produce(ctx, out); err != nil {
			return nil // only on shutdown; the batch is read again
		}
		if err := i.client.CommitRecords(ctx, records...); err != nil && ctx.Err() == nil {
			i.log.Warn("commit failed; the batch will be read again (harmless)", "error", err)
		}
	}
}

// OwnerRecords maps a batch of kyc.customers records to realtime.owners records, in order.
func OwnerRecords(records []*kgo.Record, ownersTopic string, log *slog.Logger) []*kgo.Record {
	var out []*kgo.Record
	for _, r := range records {
		d, err := push.Decode(ToMessage(r))
		if err != nil {
			log.Warn("skipping an invalid event", "position", fmt.Sprintf("%s[%d]@%d", r.Topic, r.Partition, r.Offset), "error", err)
			continue
		}
		if d.Owner == nil {
			continue
		}
		rec := &kgo.Record{Topic: ownersTopic, Key: []byte(d.Owner.CustomerID)}
		if d.Owner.OwnerID != "" {
			rec.Value, _ = json.Marshal(OwnerRecord{OwnerID: d.Owner.OwnerID})
		}
		out = append(out, rec)
	}
	return out
}

func (i *Indexer) produce(ctx context.Context, records []*kgo.Record) error {
	if len(records) == 0 {
		return nil
	}
	delay := 500 * time.Millisecond
	for attempt := 1; ; attempt++ {
		err := i.client.ProduceSync(ctx, records...).FirstErr()
		if err == nil {
			return nil
		}
		if ctx.Err() != nil || errors.Is(err, context.Canceled) {
			return ctx.Err()
		}
		i.log.Error("writing owners failed; retrying", "attempt", attempt, "retry_in", delay, "error", err)
		if err := sleep(ctx, delay); err != nil {
			return err
		}
		delay = min(delay*2, 30*time.Second)
	}
}
