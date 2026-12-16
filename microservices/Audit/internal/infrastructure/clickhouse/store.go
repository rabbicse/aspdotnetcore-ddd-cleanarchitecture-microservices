// Package clickhouse implements the audit store on ClickHouse.
package clickhouse

import (
	"context"
	_ "embed"
	"fmt"
	"strings"
	"time"

	ch "github.com/ClickHouse/clickhouse-go/v2"
	"github.com/ClickHouse/clickhouse-go/v2/lib/driver"
	"github.com/google/uuid"

	"github.com/rabbicse/aspdotnetcore-ddd-cleanarchitecture-microservices/microservices/Audit/internal/application"
	"github.com/rabbicse/aspdotnetcore-ddd-cleanarchitecture-microservices/microservices/Audit/internal/domain/audit"
)

//go:embed schema.sql
var schema string

const table = "audit_events"

// Options locate the database. The database itself must exist; Migrate creates the table.
type Options struct {
	Addr     string // host:port of the native protocol, e.g. clickhouse:9000
	Database string
	Username string
	Password string
}

// Store is the ClickHouse implementation of application.Store.
type Store struct {
	conn driver.Conn
}

var _ application.Store = (*Store)(nil)

// Open connects and pings.
func Open(ctx context.Context, o Options) (*Store, error) {
	conn, err := ch.Open(&ch.Options{
		Addr: []string{o.Addr},
		Auth: ch.Auth{Database: o.Database, Username: o.Username, Password: o.Password},
		ClientInfo: ch.ClientInfo{
			Products: []struct{ Name, Version string }{{Name: "audit-trail", Version: "1.0"}},
		},
		DialTimeout: 5 * time.Second,
	})
	if err != nil {
		return nil, fmt.Errorf("open clickhouse: %w", err)
	}

	if err := conn.Ping(ctx); err != nil {
		_ = conn.Close()
		return nil, fmt.Errorf("ping clickhouse at %s: %w", o.Addr, err)
	}
	return &Store{conn: conn}, nil
}

// Close closes the connection pool.
func (s *Store) Close() error { return s.conn.Close() }

// Migrate creates the table if it does not exist. Only the consumer calls it; the API's user cannot create tables.
func (s *Store) Migrate(ctx context.Context) error {
	if err := s.conn.Exec(ctx, schema); err != nil {
		return fmt.Errorf("create %s: %w", table, err)
	}
	return nil
}

// Ready reports whether ClickHouse answers and the table exists.
func (s *Store) Ready(ctx context.Context) error {
	if err := s.conn.Ping(ctx); err != nil {
		return err
	}

	var exists uint8
	if err := s.conn.QueryRow(ctx, "EXISTS TABLE "+table).Scan(&exists); err != nil {
		return err
	}
	if exists != 1 {
		return fmt.Errorf("table %s does not exist yet", table)
	}
	return nil
}

// Append inserts entries in one batch. A duplicate event id collapses into one row (ReplacingMergeTree + FINAL).
func (s *Store) Append(ctx context.Context, entries []audit.Entry) error {
	batch, err := s.conn.PrepareBatch(ctx, "INSERT INTO "+table+
		" (event_id, event_name, source, subject_id, occurred_on, recorded_on, topic, kafka_partition, kafka_offset, trace_id)")
	if err != nil {
		return err
	}
	defer func() { _ = batch.Abort() }()

	for _, e := range entries {
		id, err := uuid.Parse(e.EventID())
		if err != nil {
			return fmt.Errorf("event id %q: %w", e.EventID(), err)
		}

		p := e.Position()
		if err := batch.Append(id, e.EventName(), e.Source(), e.SubjectID(), e.OccurredOn(), e.RecordedOn(),
			p.Topic, p.Partition, p.Offset, e.TraceID()); err != nil {
			return err
		}
	}
	return batch.Send()
}

const selectColumns = "SELECT toString(event_id), event_name, subject_id, occurred_on, recorded_on, topic, " +
	"kafka_partition, kafka_offset, trace_id FROM " + table + " FINAL"

// Find returns matching entries, newest first. Times are bound as Unix milliseconds so no precision is lost.
func (s *Store) Find(ctx context.Context, q application.StoreQuery) ([]audit.Entry, error) {
	var where []string
	var args []any

	if q.SubjectID != "" {
		where, args = append(where, "subject_id = ?"), append(args, q.SubjectID)
	}
	if q.Source != "" {
		where, args = append(where, "source = ?"), append(args, q.Source)
	}
	if q.EventName != "" {
		where, args = append(where, "event_name = ?"), append(args, q.EventName)
	}
	if !q.From.IsZero() {
		where, args = append(where, "occurred_on >= fromUnixTimestamp64Milli(?)"), append(args, q.From.UnixMilli())
	}
	if !q.To.IsZero() {
		where, args = append(where, "occurred_on < fromUnixTimestamp64Milli(?)"), append(args, q.To.UnixMilli())
	}
	if q.After != nil {
		where = append(where, "(occurred_on, event_id) < (fromUnixTimestamp64Milli(?), toUUIDOrZero(?))")
		args = append(args, q.After.OccurredOn.UnixMilli(), q.After.EventID)
	}

	sql := selectColumns
	if len(where) > 0 {
		sql += " WHERE " + strings.Join(where, " AND ")
	}
	sql += " ORDER BY occurred_on DESC, event_id DESC LIMIT ?"
	args = append(args, q.Limit)

	return s.query(ctx, sql, args...)
}

// Get returns one entry by event id.
func (s *Store) Get(ctx context.Context, eventID string) (audit.Entry, bool, error) {
	if _, err := uuid.Parse(eventID); err != nil {
		return audit.Entry{}, false, nil
	}

	entries, err := s.query(ctx, selectColumns+" WHERE event_id = toUUID(?) LIMIT 1", eventID)
	if err != nil || len(entries) == 0 {
		return audit.Entry{}, false, err
	}
	return entries[0], true, nil
}

func (s *Store) query(ctx context.Context, sql string, args ...any) ([]audit.Entry, error) {
	rows, err := s.conn.Query(ctx, sql, args...)
	if err != nil {
		return nil, err
	}
	defer rows.Close()

	var out []audit.Entry
	for rows.Next() {
		var (
			eventID, eventName, subjectID, topic, traceID string
			occurredOn, recordedOn                        time.Time
			partition                                     int32
			offset                                        int64
		)
		if err := rows.Scan(&eventID, &eventName, &subjectID, &occurredOn, &recordedOn, &topic, &partition, &offset,
			&traceID); err != nil {
			return nil, err
		}
		out = append(out, audit.Restore(eventID, eventName, subjectID, occurredOn, recordedOn,
			audit.Position{Topic: topic, Partition: partition, Offset: offset}, traceID))
	}
	return out, rows.Err()
}
