package kafka

import (
	"context"
	"fmt"
	"log/slog"
	"strconv"
	"time"

	"github.com/twmb/franz-go/pkg/kgo"
	"go.opentelemetry.io/otel"
	"go.opentelemetry.io/otel/attribute"
	"go.opentelemetry.io/otel/propagation"
	"go.opentelemetry.io/otel/trace"

	"github.com/rabbicse/aspdotnetcore-ddd-cleanarchitecture-microservices/microservices/Realtime/internal/push"
)

// Publisher is what the dispatcher hands notifications to; *push.Hub is one.
type Publisher interface {
	Publish(n push.Notification, keys []string) (delivered, dropped int)
}

// Dispatcher turns kyc.customers and wallet.events into notifications.
type Dispatcher struct {
	client *kgo.Client
	owners *push.Owners
	hub    Publisher
	opts   Options
	log    *slog.Logger
	tracer trace.Tracer
}

// NewDispatcher creates the client: direct partition reads from the end, no group, so every replica sees every event.
func NewDispatcher(opts Options, owners *push.Owners, hub Publisher, log *slog.Logger) (*Dispatcher, error) {
	if err := opts.validate(); err != nil {
		return nil, err
	}
	client, err := kgo.NewClient(
		kgo.SeedBrokers(opts.Brokers...),
		kgo.ClientID(opts.ClientID+"-dispatcher"),
		kgo.ConsumeTopics(opts.CustomersTopic, opts.WalletTopic),
		kgo.ConsumeResetOffset(kgo.NewOffset().AtEnd()),
		kgo.FetchMaxWait(250*time.Millisecond),
	)
	if err != nil {
		return nil, fmt.Errorf("kafka client: %w", err)
	}
	return &Dispatcher{client: client, owners: owners, hub: hub, opts: opts, log: log, tracer: otel.Tracer("realtime/kafka")}, nil
}

// Close closes the client.
func (d *Dispatcher) Close() { d.client.Close() }

// Ping checks that a broker answers (readiness).
func (d *Dispatcher) Ping(ctx context.Context) error { return d.client.Ping(ctx) }

// Run dispatches until ctx ends.
func (d *Dispatcher) Run(ctx context.Context) error {
	d.log.Info("dispatcher started", "topics", []string{d.opts.CustomersTopic, d.opts.WalletTopic})
	for {
		fetches := d.client.PollRecords(ctx, 500)
		if fetches.IsClientClosed() || ctx.Err() != nil {
			return nil
		}
		logFetchErrors(d.log, fetches)
		for _, r := range fetches.Records() {
			Dispatch(ToMessage(r), d.owners, d.hub, d.log, d.span(r))
		}
	}
}

// Dispatch handles one event: it updates the owner index (so a wallet event right after the customer's verification
// already reaches the owner, without waiting for realtime.owners) and publishes the notification.
func Dispatch(m push.Message, owners *push.Owners, hub Publisher, log *slog.Logger, span trace.Span) {
	defer span.End()
	decoded, err := push.Decode(m)
	if err != nil {
		log.Warn("skipping an invalid event", "topic", m.Topic, "error", err)
		return
	}
	if decoded.Owner != nil {
		owners.Apply(*decoded.Owner)
	}
	if decoded.Push == nil {
		return
	}
	delivered, dropped := hub.Publish(decoded.Push.Notification, decoded.Push.Keys(owners))
	span.SetAttributes(attribute.Int("realtime.delivered", delivered), attribute.Int("realtime.dropped", dropped))
	if dropped > 0 {
		log.Info("dropped slow connections", "count", dropped)
	}
	log.Debug("pushed", "event", decoded.Push.Notification.Event, "delivered", delivered)
}

// span continues the publisher's trace, so one trace shows the request, the event and the push.
func (d *Dispatcher) span(r *kgo.Record) trace.Span {
	carrier := propagation.MapCarrier{}
	name := ""
	for _, h := range r.Headers {
		carrier[h.Key] = string(h.Value)
		if h.Key == push.HeaderEventName {
			name = string(h.Value)
		}
	}
	parent := propagation.TraceContext{}.Extract(context.Background(), carrier)
	_, span := d.tracer.Start(parent, "push "+name,
		trace.WithSpanKind(trace.SpanKindConsumer),
		trace.WithAttributes(
			attribute.String("messaging.system", "kafka"),
			attribute.String("messaging.operation.type", "process"),
			attribute.String("messaging.destination.name", r.Topic),
			attribute.Int64("messaging.destination.partition.id", int64(r.Partition)),
			attribute.String("messaging.kafka.offset", strconv.FormatInt(r.Offset, 10)),
			attribute.String("messaging.message.id", carrier[push.HeaderEventID]),
			attribute.String("event.name", name),
		))
	return span
}
