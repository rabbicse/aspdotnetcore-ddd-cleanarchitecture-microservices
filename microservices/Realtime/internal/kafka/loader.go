package kafka

import (
	"context"
	"encoding/json"
	"fmt"
	"log/slog"
	"sync/atomic"
	"time"

	"github.com/twmb/franz-go/pkg/kadm"
	"github.com/twmb/franz-go/pkg/kgo"

	"github.com/rabbicse/aspdotnetcore-ddd-cleanarchitecture-microservices/microservices/Realtime/internal/push"
)

// Loader reads realtime.owners into the owner index, from the start, and keeps following it.
type Loader struct {
	client *kgo.Client
	owners *push.Owners
	opts   Options
	log    *slog.Logger
	ready  atomic.Bool
}

// idlePoll is how long a poll may find nothing before the loader counts as caught up.
const idlePoll = 2 * time.Second

// NewLoader creates the client (direct partition reads, no group).
func NewLoader(opts Options, owners *push.Owners, log *slog.Logger) (*Loader, error) {
	if err := opts.validate(); err != nil {
		return nil, err
	}
	client, err := kgo.NewClient(
		kgo.SeedBrokers(opts.Brokers...),
		kgo.ClientID(opts.ClientID+"-loader"),
		kgo.ConsumeTopics(opts.OwnersTopic),
		kgo.ConsumeResetOffset(kgo.NewOffset().AtStart()),
		kgo.FetchMaxWait(500*time.Millisecond),
	)
	if err != nil {
		return nil, fmt.Errorf("kafka client: %w", err)
	}
	return &Loader{client: client, owners: owners, opts: opts, log: log}, nil
}

// Close closes the client.
func (l *Loader) Close() { l.client.Close() }

// Ready reports whether the index has caught up with realtime.owners as it was when the loader started.
func (l *Loader) Ready() bool { return l.ready.Load() }

// Run loads until ctx ends.
func (l *Loader) Run(ctx context.Context) error {
	ends, err := l.endOffsets(ctx)
	if err != nil {
		return err
	}
	read := map[int32]int64{}
	caughtUp := func() bool {
		for p, end := range ends {
			if read[p] < end {
				return false
			}
		}
		return true
	}
	l.markReadyIf(caughtUp())

	for {
		pollCtx, cancel := context.WithTimeout(ctx, idlePoll)
		fetches := l.client.PollFetches(pollCtx)
		cancel()
		if fetches.IsClientClosed() || ctx.Err() != nil {
			return nil
		}
		logFetchErrors(l.log, fetches)

		records := fetches.Records()
		if len(records) == 0 && pollCtx.Err() != nil {
			l.markReadyIf(true) // nothing more to read
			continue
		}
		for _, r := range records {
			l.apply(r)
			read[r.Partition] = r.Offset + 1
		}
		l.markReadyIf(caughtUp())
	}
}

func (l *Loader) apply(r *kgo.Record) {
	customerID := string(r.Key)
	if !push.IsUUID(customerID) {
		return
	}
	if r.Value == nil {
		l.owners.Apply(push.OwnerChange{CustomerID: customerID})
		return
	}
	var v OwnerRecord
	if err := json.Unmarshal(r.Value, &v); err != nil || v.OwnerID == "" {
		l.log.Warn("skipping a malformed owner record", "position", fmt.Sprintf("%s[%d]@%d", r.Topic, r.Partition, r.Offset))
		return
	}
	l.owners.Apply(push.OwnerChange{CustomerID: customerID, OwnerID: v.OwnerID})
}

func (l *Loader) markReadyIf(ok bool) {
	if ok && !l.ready.Swap(true) {
		l.log.Info("owner index loaded", "customers", l.owners.Len())
	}
}

// endOffsets are the topic's partition end offsets now, retried until the broker answers.
func (l *Loader) endOffsets(ctx context.Context) (map[int32]int64, error) {
	delay := time.Second
	for {
		listed, err := kadm.NewClient(l.client).ListEndOffsets(ctx, l.opts.OwnersTopic)
		if err == nil {
			err = listed.Error()
		}
		if err == nil {
			ends := map[int32]int64{}
			listed.Each(func(o kadm.ListedOffset) { ends[o.Partition] = o.Offset })
			return ends, nil
		}
		l.log.Warn("reading the owners topic's end offsets failed; retrying", "retry_in", delay, "error", err)
		if err := sleep(ctx, delay); err != nil {
			return nil, err
		}
		delay = min(delay*2, 15*time.Second)
	}
}
