// Package clickhouse implements the audit store on ClickHouse.
package clickhouse

import (
	"context"
	"crypto/sha256"
	_ "embed"
	"encoding/hex"
	"fmt"
	"regexp"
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

// The table the store reads and writes (schema.sql). Version 1, audit_events, kept the LAST delivery of an event;
// version 2 keeps the first. ClickHouse cannot change a ReplacingMergeTree's version column in place, and the
// services may not ALTER or DROP anything, so version 2 is a new table and Migrate copies version 1 into it once.
const (
	table       = "audit_events_v2"
	legacyTable = "audit_events"

	// migrationsTable records one-off data migrations, so they run once per database.
	migrationsTable = "audit_schema_migrations"
	copyLegacyRows  = "0002-copy-audit_events-into-audit_events_v2"

	columns = "event_id, event_name, source, subject_id, occurred_on, recorded_on, topic, kafka_partition, " +
		"kafka_offset, trace_id"
)

const createMigrationsTable = "CREATE TABLE IF NOT EXISTS " + migrationsTable +
	" (name String, applied_on DateTime64(3, 'UTC')) ENGINE = MergeTree ORDER BY name"

// Options locate the database. The database itself must exist; Migrate creates the table.
type Options struct {
	// Addr is host:port of the native protocol, e.g. clickhouse:9000, or a comma-separated list of the replicas of
	// one shard (clickhouse:9000,clickhouse-2:9000, the ha overlay): connections go round robin over the list and
	// skip a replica that does not answer.
	Addr     string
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
		Addr:             Addrs(o.Addr),
		ConnOpenStrategy: ch.ConnOpenRoundRobin,
		Auth:             ch.Auth{Database: o.Database, Username: o.Username, Password: o.Password},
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

// Addrs splits a comma-separated address list (Options.Addr), dropping blanks.
func Addrs(list string) []string {
	var out []string
	for _, a := range strings.Split(list, ",") {
		if a = strings.TrimSpace(a); a != "" {
			out = append(out, a)
		}
	}
	return out
}

// Close closes the connection pool.
func (s *Store) Close() error { return s.conn.Close() }

// mergeTreeEngine matches the engines schema.sql and createMigrationsTable use.
var mergeTreeEngine = regexp.MustCompile(`ENGINE = (Replacing)?MergeTree\b`)

// Replicated rewrites a CREATE TABLE for a Replicated database: MergeTree becomes ReplicatedMergeTree and
// ReplacingMergeTree(v) ReplicatedReplacingMergeTree(v), with no path arguments (the server's default,
// /clickhouse/tables/{uuid}/{shard} and {replica}, the same on every replica). A plain MergeTree in a Replicated
// database would be created on every replica but each would keep its own rows.
func Replicated(stmt string) string {
	return mergeTreeEngine.ReplaceAllString(stmt, "ENGINE = Replicated${1}MergeTree")
}

// replicatedDatabase reports whether the connection's database has the Replicated engine (the ha overlay's
// audit-init.sh creates it so on every replica; a single server keeps Atomic).
func (s *Store) replicatedDatabase(ctx context.Context) (bool, error) {
	var engine string
	if err := s.conn.QueryRow(ctx, "SELECT engine FROM system.databases WHERE name = currentDatabase()").
		Scan(&engine); err != nil {
		return false, fmt.Errorf("read the database engine: %w", err)
	}
	return engine == "Replicated", nil
}

// Migrate creates the table if it does not exist and, the first time it runs on a database that still has the
// version 1 table, copies its rows across. Only the consumer calls it; the API's user cannot create tables.
//
// The copy is safe to repeat: it inserts the same rows, which the table collapses (the first recording wins, and a
// copied row keeps its recorded_on). So a crash between the copy and its record just copies again on the next start.
// Stop the version 1 consumer before starting this one (compose recreates the container, which does): a row it
// wrote to audit_events after the copy would not reach audit_events_v2.
//
// On a Replicated database (the ha overlay) the tables are created as their Replicated variants, and the DDL reaches
// the other replicas through the database's log in Keeper.
func (s *Store) Migrate(ctx context.Context) error {
	replicated, err := s.replicatedDatabase(ctx)
	if err != nil {
		return err
	}
	create, createMigrations := schema, createMigrationsTable
	if replicated {
		create, createMigrations = Replicated(create), Replicated(createMigrations)
	}

	if err := s.conn.Exec(ctx, create); err != nil {
		return fmt.Errorf("create %s: %w", table, err)
	}
	if err := s.conn.Exec(ctx, createMigrations); err != nil {
		return fmt.Errorf("create %s: %w", migrationsTable, err)
	}

	legacy, err := s.tableExists(ctx, legacyTable)
	if err != nil || !legacy {
		return err
	}

	var applied uint64
	if err := s.conn.QueryRow(ctx, "SELECT count() FROM "+migrationsTable+" WHERE name = ?", copyLegacyRows).
		Scan(&applied); err != nil {
		return fmt.Errorf("read %s: %w", migrationsTable, err)
	}
	if applied > 0 {
		return nil
	}

	if err := s.conn.Exec(ctx, "INSERT INTO "+table+" ("+columns+") SELECT "+columns+" FROM "+legacyTable); err != nil {
		return fmt.Errorf("copy %s into %s: %w", legacyTable, table, err)
	}
	if err := s.conn.Exec(ctx, "INSERT INTO "+migrationsTable+" (name, applied_on) VALUES (?, now64(3))",
		copyLegacyRows); err != nil {
		return fmt.Errorf("record migration %s: %w", copyLegacyRows, err)
	}
	return nil
}

func (s *Store) tableExists(ctx context.Context, name string) (bool, error) {
	var exists uint8
	if err := s.conn.QueryRow(ctx, "EXISTS TABLE "+name).Scan(&exists); err != nil {
		return false, err
	}
	return exists == 1, nil
}

// Ready reports whether ClickHouse answers and the table exists.
func (s *Store) Ready(ctx context.Context) error {
	if err := s.conn.Ping(ctx); err != nil {
		return err
	}

	exists, err := s.tableExists(ctx, table)
	if err != nil {
		return err
	}
	if !exists {
		return fmt.Errorf("table %s does not exist yet", table)
	}
	return nil
}

// Append inserts entries in one batch. A redelivered event collapses into one row, the first recording
// (ReplacingMergeTree with first_recorded_rank as the version, and FINAL on every read).
//
// The insert carries a deduplication token made from the batch's event ids, so a retry of the same batch (the
// consumer retries a failed store call, with a new recorded_on, after an insert that may have reached the server) is
// dropped whole by a ReplicatedMergeTree instead of adding a second copy of every row. A single server's MergeTree
// keeps no deduplication window and ignores the token; there FINAL alone hides the copies.
func (s *Store) Append(ctx context.Context, entries []audit.Entry) error {
	ids := make([]string, len(entries))
	for i, e := range entries {
		ids[i] = e.EventID()
	}
	ctx = ch.Context(ctx, ch.WithSettings(ch.Settings{"insert_deduplication_token": DeduplicationToken(table, ids)}))

	batch, err := s.conn.PrepareBatch(ctx, "INSERT INTO "+table+" ("+columns+")")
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

// DeduplicationToken identifies one insert of these event ids into table: the same ids in the same order give the
// same token. ClickHouse remembers the tokens of the last inserts (replicated_deduplication_window) and skips an
// insert whose token it has seen.
func DeduplicationToken(table string, eventIDs []string) string {
	h := sha256.New()
	h.Write([]byte(table))
	for _, id := range eventIDs {
		h.Write([]byte{0})
		h.Write([]byte(id))
	}
	return table + "-" + hex.EncodeToString(h.Sum(nil))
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

	// The sorting key also holds source and occurred_on, so a publisher that reused an event id for a different
	// event would leave two rows. Answer the first one recorded, so Get is deterministic even then.
	entries, err := s.query(ctx, selectColumns+" WHERE event_id = toUUID(?) ORDER BY recorded_on, occurred_on LIMIT 1",
		eventID)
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
