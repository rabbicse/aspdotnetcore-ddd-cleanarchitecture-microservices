// Package kafka reads integration events from Kafka and hands them to the ingestor.
//
// Delivery is at least once: offsets are committed only after the batch is stored (or dead-lettered), and the store
// is idempotent by event id. A store failure is retried with backoff for as long as it takes, because dropping an
// event would leave a hole in the numbers. Only messages that can never become a fact (missing or malformed headers,
// a payload that breaks the contract) go to the dead-letter topic; events analytics does not keep are skipped.
package kafka

import (
	"context"
	"errors"
	"fmt"
	"log/slog"
	"strconv"
	"time"

	"github.com/twmb/franz-go/pkg/kadm"
	"github.com/twmb/franz-go/pkg/kerr"
	"github.com/twmb/franz-go/pkg/kgo"
	"go.opentelemetry.io/otel"
	"go.opentelemetry.io/otel/attribute"
	"go.opentelemetry.io/otel/codes"
	"go.opentelemetry.io/otel/propagation"
	"go.opentelemetry.io/otel/trace"

	"github.com/rabbicse/aspdotnetcore-ddd-cleanarchitecture-microservices/microservices/Analytics/internal/application"
)

// Dead-letter headers, the same names Mehedi.EventBus.Kafka uses.
const (
	HeaderDeadLetterError          = "dlq-error"
	HeaderDeadLetterErrorType      = "dlq-error-type"
	HeaderDeadLetterSourceTopic    = "dlq-source-topic"
	HeaderDeadLetterSourcePosition = "dlq-source-position"
	HeaderDeadLetterConsumer       = "dlq-consumer"
	HeaderDeadLetterAttempts       = "dlq-attempts"
)

// Options configure the consumer.
type Options struct {
	Brokers         []string
	ClientID        string
	GroupID         string
	Topics          []string
	DeadLetterTopic string
	BatchSize       int
	// MaxBackoff caps the wait between retries of a failed store call.
	MaxBackoff time.Duration
}

// Ingestor is the use case the consumer drives.
type Ingestor interface {
	Ingest(ctx context.Context, messages []application.Message) (application.Result, error)
}

// Consumer polls batches, ingests them and commits.
type Consumer struct {
	client   *kgo.Client
	ingestor Ingestor
	opts     Options
	log      *slog.Logger
	tracer   trace.Tracer
}

// NewConsumer creates the Kafka client. It does not connect until Run or EnsureDeadLetterTopic.
func NewConsumer(opts Options, ingestor Ingestor, log *slog.Logger) (*Consumer, error) {
	if len(opts.Brokers) == 0 || opts.GroupID == "" || len(opts.Topics) == 0 || opts.DeadLetterTopic == "" {
		return nil, errors.New("kafka: brokers, group id, topics and dead-letter topic are required")
	}
	if opts.BatchSize <= 0 {
		opts.BatchSize = 500
	}
	if opts.MaxBackoff <= 0 {
		opts.MaxBackoff = 30 * time.Second
	}

	client, err := kgo.NewClient(
		kgo.SeedBrokers(opts.Brokers...),
		kgo.ClientID(opts.ClientID),
		kgo.ConsumerGroup(opts.GroupID),
		kgo.ConsumeTopics(opts.Topics...),
		kgo.ConsumeResetOffset(kgo.NewOffset().AtStart()), // a new group reads the whole retained history
		kgo.DisableAutoCommit(),
		kgo.FetchMaxWait(500*time.Millisecond),
	)
	if err != nil {
		return nil, fmt.Errorf("kafka client: %w", err)
	}

	return &Consumer{
		client:   client,
		ingestor: ingestor,
		opts:     opts,
		log:      log,
		tracer:   otel.Tracer("analytics/kafka"),
	}, nil
}

// Close leaves the group and closes the client.
func (c *Consumer) Close() { c.client.Close() }

// EnsureDeadLetterTopic creates the dead-letter topic when it does not exist (broker defaults for partitions and
// replication).
func (c *Consumer) EnsureDeadLetterTopic(ctx context.Context) error {
	responses, err := kadm.NewClient(c.client).CreateTopics(ctx, -1, -1, nil, c.opts.DeadLetterTopic)
	if err != nil {
		return fmt.Errorf("create topic %s: %w", c.opts.DeadLetterTopic, err)
	}
	for _, r := range responses {
		if r.Err != nil && !errors.Is(r.Err, kerr.TopicAlreadyExists) {
			return fmt.Errorf("create topic %s: %w", r.Topic, r.Err)
		}
	}
	return nil
}

// Run consumes until ctx is cancelled. It returns nil on cancellation.
func (c *Consumer) Run(ctx context.Context) error {
	c.log.Info("analytics consumer started", "group", c.opts.GroupID, "topics", c.opts.Topics)

	for {
		fetches := c.client.PollRecords(ctx, c.opts.BatchSize)
		if fetches.IsClientClosed() || ctx.Err() != nil {
			return nil
		}

		fetches.EachError(func(topic string, partition int32, err error) {
			if !errors.Is(err, context.Canceled) {
				c.log.Warn("fetch failed", "topic", topic, "partition", partition, "error", err)
			}
		})

		records := fetches.Records()
		if len(records) == 0 {
			continue
		}

		if err := c.handle(ctx, records); err != nil {
			if ctx.Err() != nil {
				return nil // shutting down; the uncommitted batch is redelivered to whoever takes the partitions
			}
			return err
		}

		if err := c.client.CommitRecords(ctx, records...); err != nil && ctx.Err() == nil {
			// Harmless: the batch is redelivered and the store ignores what it already has.
			c.log.Warn("commit failed; the batch will be redelivered", "records", len(records), "error", err)
		}
	}
}

func (c *Consumer) handle(ctx context.Context, records []*kgo.Record) error {
	messages := make([]application.Message, len(records))
	byPosition := make(map[application.Position]*kgo.Record, len(records))
	spans := make([]trace.Span, len(records))

	for i, r := range records {
		messages[i] = ToMessage(r)
		byPosition[messages[i].Position] = r
		spans[i] = c.startSpan(r, messages[i])
	}
	defer func() {
		for _, s := range spans {
			s.End()
		}
	}()

	result, err := c.ingestWithRetry(ctx, messages, spans)
	if err != nil {
		return err
	}

	for _, r := range result.Rejected {
		if err := c.deadLetter(ctx, byPosition[r.Message.Position], r.Reason); err != nil {
			return err
		}
	}

	c.log.Debug("batch ingested", "records", len(records), "stored", result.Stored, "skipped", result.Skipped,
		"dead_lettered", len(result.Rejected))
	return nil
}

func (c *Consumer) ingestWithRetry(ctx context.Context, messages []application.Message, spans []trace.Span) (application.Result, error) {
	delay := 500 * time.Millisecond
	for attempt := 1; ; attempt++ {
		result, err := c.ingestor.Ingest(ctx, messages)
		if err == nil {
			return result, nil
		}
		if ctx.Err() != nil {
			return application.Result{}, ctx.Err()
		}

		c.log.Error("storing the batch failed; retrying", "attempt", attempt, "retry_in", delay, "error", err)
		for _, s := range spans {
			s.AddEvent("store failed", trace.WithAttributes(attribute.Int("attempt", attempt)))
		}

		select {
		case <-ctx.Done():
			return application.Result{}, ctx.Err()
		case <-time.After(delay):
		}
		delay = min(delay*2, c.opts.MaxBackoff)
	}
}

func (c *Consumer) deadLetter(ctx context.Context, r *kgo.Record, reason error) error {
	headers := append([]kgo.RecordHeader{}, r.Headers...)
	headers = append(headers,
		kgo.RecordHeader{Key: HeaderDeadLetterError, Value: []byte(truncate(reason.Error(), 1000))},
		kgo.RecordHeader{Key: HeaderDeadLetterErrorType, Value: []byte("analytics.invalid-event")},
		kgo.RecordHeader{Key: HeaderDeadLetterSourceTopic, Value: []byte(r.Topic)},
		kgo.RecordHeader{Key: HeaderDeadLetterSourcePosition, Value: []byte(fmt.Sprintf("%s[%d]@%d", r.Topic, r.Partition, r.Offset))},
		kgo.RecordHeader{Key: HeaderDeadLetterConsumer, Value: []byte(c.opts.GroupID)},
		kgo.RecordHeader{Key: HeaderDeadLetterAttempts, Value: []byte("1")},
	)

	dead := &kgo.Record{Topic: c.opts.DeadLetterTopic, Key: r.Key, Value: r.Value, Headers: headers}

	delay := 500 * time.Millisecond
	for {
		err := c.client.ProduceSync(ctx, dead).FirstErr()
		if err == nil {
			c.log.Warn("message dead-lettered", "position", fmt.Sprintf("%s[%d]@%d", r.Topic, r.Partition, r.Offset),
				"reason", reason.Error())
			return nil
		}
		if ctx.Err() != nil {
			return ctx.Err()
		}

		c.log.Error("dead-lettering failed; retrying", "retry_in", delay, "error", err)
		select {
		case <-ctx.Done():
			return ctx.Err()
		case <-time.After(delay):
		}
		delay = min(delay*2, c.opts.MaxBackoff)
	}
}

// startSpan continues the publisher's trace, so one trace shows the event from the request that caused it to the
// analytics store.
func (c *Consumer) startSpan(r *kgo.Record, m application.Message) trace.Span {
	parent := propagation.TraceContext{}.Extract(context.Background(), propagation.MapCarrier(m.Headers))
	name := m.Headers[application.HeaderEventName]

	_, span := c.tracer.Start(parent, "process "+name,
		trace.WithSpanKind(trace.SpanKindConsumer),
		trace.WithAttributes(
			attribute.String("messaging.system", "kafka"),
			attribute.String("messaging.operation.type", "process"),
			attribute.String("messaging.destination.name", r.Topic),
			attribute.String("messaging.consumer.group.name", c.opts.GroupID),
			attribute.Int64("messaging.destination.partition.id", int64(r.Partition)),
			attribute.String("messaging.kafka.offset", strconv.FormatInt(r.Offset, 10)),
			attribute.String("messaging.message.id", m.Headers[application.HeaderEventID]),
			attribute.String("event.name", name),
		))
	if name == "" {
		span.SetStatus(codes.Error, "missing event-name header")
	}
	return span
}

// ToMessage converts a Kafka record into the application's message. Header values are UTF-8; when a header repeats,
// the last value wins (as in Mehedi.EventBus.Kafka).
func ToMessage(r *kgo.Record) application.Message {
	headers := make(map[string]string, len(r.Headers))
	for _, h := range r.Headers {
		headers[h.Key] = string(h.Value)
	}

	return application.Message{
		Headers:  headers,
		Key:      string(r.Key),
		Value:    r.Value,
		Position: application.Position{Topic: r.Topic, Partition: r.Partition, Offset: r.Offset},
	}
}

func truncate(s string, n int) string {
	if len(s) <= n {
		return s
	}
	return s[:n]
}
