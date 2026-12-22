//go:build integration

package clickhouse_test

import (
	"context"
	"fmt"
	"strings"
	"testing"
	"time"

	ch "github.com/ClickHouse/clickhouse-go/v2"

	"github.com/rabbicse/aspdotnetcore-ddd-cleanarchitecture-microservices/microservices/Audit/internal/application"
	"github.com/rabbicse/aspdotnetcore-ddd-cleanarchitecture-microservices/microservices/Audit/internal/domain/audit"
	"github.com/rabbicse/aspdotnetcore-ddd-cleanarchitecture-microservices/microservices/Audit/internal/infrastructure/clickhouse"
	"github.com/rabbicse/aspdotnetcore-ddd-cleanarchitecture-microservices/microservices/Audit/internal/testsupport"
)

var base = time.Date(2026, 12, 16, 9, 0, 0, 0, time.UTC)

// One server for all scenarios (started by TestClickHouseStore); each scenario uses its own subject ids so they
// do not see each other's rows.
var server testsupport.ClickHouse

func setup(t *testing.T) (*clickhouse.Store, *clickhouse.Store) {
	t.Helper()
	ctx := context.Background()

	writer, err := clickhouse.Open(ctx, server.Writer())
	if err != nil {
		t.Fatal(err)
	}
	t.Cleanup(func() { _ = writer.Close() })
	if err := writer.Migrate(ctx); err != nil {
		t.Fatal(err)
	}

	reader, err := clickhouse.Open(ctx, server.Reader())
	if err != nil {
		t.Fatal(err)
	}
	t.Cleanup(func() { _ = reader.Close() })
	return writer, reader
}

func entry(t *testing.T, id int, subject, name string, occurred time.Time, offset int64) audit.Entry {
	t.Helper()
	return recordedEntry(t, id, subject, name, occurred, occurred.Add(time.Second), offset)
}

func recordedEntry(t *testing.T, id int, subject, name string, occurred, recorded time.Time, offset int64) audit.Entry {
	t.Helper()
	e, err := audit.NewEntry(audit.NewEntryParams{
		EventID:    fmt.Sprintf("00000000-0000-4000-8000-%012d", id),
		EventName:  name,
		SubjectID:  subject,
		OccurredOn: occurred,
		RecordedOn: recorded,
		Position:   audit.Position{Topic: "kyc.customers", Partition: 1, Offset: offset},
		TraceID:    "4bf92f3577b34da6a3ce929d0e0e4736",
	})
	if err != nil {
		t.Fatal(err)
	}
	return e
}

// The container is shared, so all scenarios run as subtests of one test that owns it.
func TestClickHouseStore(t *testing.T) {
	server = testsupport.StartClickHouse(t)

	t.Run("migrate copies the version 1 table once", testMigrateCopiesTheLegacyTable)
	t.Run("append then read back", testAppendThenGet)
	t.Run("a redelivered event is stored once", testRedeliveryIsIdempotent)
	t.Run("search filters and pages newest first", testSearchFiltersAndPages)
	t.Run("the services cannot change or delete rows", testUsersAreAppendOnly)
	t.Run("ready after migrating", testReady)
	t.Run("a retried batch is read once", func(t *testing.T) { testRetriedBatch(t, false) })
}

// The ha overlay: the same scenarios on a Replicated database (one replica, embedded Keeper). The table is created
// as ReplicatedReplacingMergeTree, and a retried batch is dropped whole by its deduplication token. (No version 1
// table there: ha starts on fresh volumes, and a plain MergeTree is refused in a Replicated database.)
func TestClickHouseStoreOnReplicatedDatabase(t *testing.T) {
	server = testsupport.StartReplicatedClickHouse(t)

	t.Run("the tables are replicated", testTablesAreReplicated)
	t.Run("append then read back", testAppendThenGet)
	t.Run("a redelivered event is stored once", testRedeliveryIsIdempotent)
	t.Run("search filters and pages newest first", testSearchFiltersAndPages)
	t.Run("the services cannot change or delete rows", testUsersAreAppendOnly)
	t.Run("ready after migrating", testReady)
	t.Run("a retried batch is deduplicated on insert", func(t *testing.T) { testRetriedBatch(t, true) })
}

func rawConn(t *testing.T) ch.Conn {
	t.Helper()
	opts := server.Writer()
	conn, err := ch.Open(&ch.Options{Addr: []string{opts.Addr},
		Auth: ch.Auth{Database: opts.Database, Username: opts.Username, Password: opts.Password}})
	if err != nil {
		t.Fatal(err)
	}
	t.Cleanup(func() { _ = conn.Close() })
	return conn
}

func testTablesAreReplicated(t *testing.T) {
	setup(t)
	conn := rawConn(t)
	rows, err := conn.Query(context.Background(),
		"SELECT name, engine FROM system.tables WHERE database = currentDatabase() ORDER BY name")
	if err != nil {
		t.Fatal(err)
	}
	defer rows.Close()
	got := map[string]string{}
	for rows.Next() {
		var name, engine string
		if err := rows.Scan(&name, &engine); err != nil {
			t.Fatal(err)
		}
		got[name] = engine
	}
	want := map[string]string{"audit_events_v2": "ReplicatedReplacingMergeTree",
		"audit_schema_migrations": "ReplicatedMergeTree"}
	if fmt.Sprint(got) != fmt.Sprint(want) {
		t.Errorf("tables = %v, want %v", got, want)
	}
}

// testRetriedBatch: the consumer retries a failed store call with the same events and a new recorded_on. Readers
// see each event once either way (FINAL); on a replicated table the retry does not even add rows.
func testRetriedBatch(t *testing.T, replicated bool) {
	writer, reader := setup(t)
	ctx := context.Background()
	batch := func(recorded time.Time) []audit.Entry {
		return []audit.Entry{
			recordedEntry(t, 500, "subject-retry", "kyc.customer-created.v1", base, recorded, 1),
			recordedEntry(t, 501, "subject-retry", "kyc.customer-verified.v1", base.Add(time.Second), recorded, 2),
		}
	}
	for _, recorded := range []time.Time{base.Add(time.Second), base.Add(time.Minute)} {
		if err := writer.Append(ctx, batch(recorded)); err != nil {
			t.Fatal(err)
		}
	}

	items, err := reader.Find(ctx, application.StoreQuery{SubjectID: "subject-retry", Limit: 10})
	if err != nil || len(items) != 2 {
		t.Fatalf("Find = %d items, %v; want 2", len(items), err)
	}
	for _, e := range items {
		if !e.RecordedOn().Equal(base.Add(time.Second)) {
			t.Errorf("%s recorded_on = %v, want the first attempt's", e.EventID(), e.RecordedOn())
		}
	}

	// A single server keeps no deduplication window: both inserts land, and FINAL (or a merge, at any moment)
	// collapses them, so the raw count there is not deterministic.
	if !replicated {
		return
	}
	var raw uint64
	if err := rawConn(t).QueryRow(ctx,
		"SELECT count() FROM audit_events_v2 WHERE subject_id = 'subject-retry'").Scan(&raw); err != nil {
		t.Fatal(err)
	}
	if raw != 2 {
		t.Errorf("rows without FINAL = %d, want 2 (the retry dropped by its token)", raw)
	}
}

func testAppendThenGet(t *testing.T) {
	writer, reader := setup(t)
	ctx := context.Background()
	occurred := base.Add(123 * time.Millisecond)
	e := entry(t, 1, "subject-get", "kyc.customer-created.v1", occurred, 41)

	if err := writer.Append(ctx, []audit.Entry{e}); err != nil {
		t.Fatal(err)
	}

	got, found, err := reader.Get(ctx, e.EventID())
	if err != nil || !found {
		t.Fatalf("Get = %v, %v", found, err)
	}
	if got.EventName() != e.EventName() || got.Source() != "kyc" || got.SubjectID() != "subject-get" ||
		!got.OccurredOn().Equal(occurred) || !got.RecordedOn().Equal(e.RecordedOn()) ||
		got.Position() != e.Position() || got.TraceID() != e.TraceID() {
		t.Errorf("got %+v\nwant %+v", got, e)
	}

	if _, found, err := reader.Get(ctx, "00000000-0000-4000-8000-999999999999"); err != nil || found {
		t.Errorf("missing id: found=%v err=%v", found, err)
	}
	if _, found, err := reader.Get(ctx, "not-a-uuid"); err != nil || found {
		t.Errorf("malformed id: found=%v err=%v", found, err)
	}
}

func testRedeliveryIsIdempotent(t *testing.T) {
	writer, reader := setup(t)
	ctx := context.Background()
	first := recordedEntry(t, 2, "subject-dup", "kyc.customer-created.v1", base, base.Add(time.Second), 10)
	// The same event read again later from another offset: the outbox published it twice, or the consumer crashed
	// between the insert and the offset commit and a rebalance redelivered it.
	again := recordedEntry(t, 2, "subject-dup", "kyc.customer-created.v1", base, base.Add(time.Minute), 99)
	other := recordedEntry(t, 3, "subject-dup", "kyc.customer-verified.v1", base.Add(time.Second), base.Add(time.Minute), 100)

	// Separate inserts, so the rows sit in separate parts and only FINAL collapses them.
	for _, batch := range [][]audit.Entry{{first}, {again, other}, {again}} {
		if err := writer.Append(ctx, batch); err != nil {
			t.Fatal(err)
		}
	}

	items, err := reader.Find(ctx, application.StoreQuery{SubjectID: "subject-dup", Limit: 10})
	if err != nil {
		t.Fatal(err)
	}
	if len(items) != 2 {
		t.Fatalf("rows = %d, want 2", len(items))
	}

	// The first recording wins, not the latest redelivery.
	got, found, err := reader.Get(ctx, first.EventID())
	if err != nil || !found {
		t.Fatalf("Get = %v, %v", found, err)
	}
	if !got.RecordedOn().Equal(first.RecordedOn()) || got.Position() != first.Position() {
		t.Errorf("kept recorded_on %v at %+v, want the first delivery (%v at %+v)",
			got.RecordedOn(), got.Position(), first.RecordedOn(), first.Position())
	}
	if items[1].EventID() != first.EventID() || items[1].Position() != first.Position() {
		t.Errorf("Find kept %+v, want the first delivery", items[1])
	}
}

// legacySchema is the version 1 table as deployments before audit_events_v2 created it (no version column: the
// last delivery won).
const legacySchema = `CREATE TABLE IF NOT EXISTS audit_events
(
    event_id UUID, event_name LowCardinality(String), source LowCardinality(String), subject_id String,
    occurred_on DateTime64(3, 'UTC'), recorded_on DateTime64(3, 'UTC'), topic LowCardinality(String),
    kafka_partition Int32, kafka_offset Int64, trace_id String
)
ENGINE = ReplacingMergeTree
PARTITION BY toYYYYMM(occurred_on)
ORDER BY (source, occurred_on, event_id)`

func testMigrateCopiesTheLegacyTable(t *testing.T) {
	ctx := context.Background()
	opts := server.Writer()
	conn, err := ch.Open(&ch.Options{Addr: []string{opts.Addr},
		Auth: ch.Auth{Database: opts.Database, Username: opts.Username, Password: opts.Password}})
	if err != nil {
		t.Fatal(err)
	}
	defer func() { _ = conn.Close() }()

	if err := conn.Exec(ctx, legacySchema); err != nil {
		t.Fatal(err)
	}
	// Event 400 delivered twice (offsets 10 then 20), event 401 once.
	for _, row := range []struct {
		id       int
		recorded time.Duration
		offset   int64
	}{{400, time.Second, 10}, {400, time.Minute, 20}, {401, time.Second, 11}} {
		if err := conn.Exec(ctx, `INSERT INTO audit_events (event_id, event_name, source, subject_id, occurred_on,
			recorded_on, topic, kafka_partition, kafka_offset, trace_id) VALUES (toUUID(?), 'kyc.customer-created.v1',
			'kyc', 'subject-legacy', fromUnixTimestamp64Milli(?), fromUnixTimestamp64Milli(?), 'kyc.customers', 0, ?, '')`,
			fmt.Sprintf("00000000-0000-4000-8000-%012d", row.id), base.Add(time.Duration(row.id)*time.Second).UnixMilli(),
			base.Add(row.recorded).UnixMilli(), row.offset); err != nil {
			t.Fatal(err)
		}
	}

	// setup migrates (and copies); migrating twice more must not copy again.
	writer, reader := setup(t)
	copied := rawCount(t, conn)
	for range 2 {
		if err := writer.Migrate(ctx); err != nil {
			t.Fatal(err)
		}
	}
	if again := rawCount(t, conn); copied == 0 || again != copied {
		t.Errorf("raw rows after the first migration = %d, after two more = %d; want the copy to run once", copied, again)
	}

	items, err := reader.Find(ctx, application.StoreQuery{SubjectID: "subject-legacy", Limit: 10})
	if err != nil {
		t.Fatal(err)
	}
	if len(items) != 2 {
		t.Fatalf("rows = %d, want 2", len(items))
	}
	if got := items[1]; got.Position().Offset != 10 || !got.RecordedOn().Equal(base.Add(time.Second)) {
		t.Errorf("event 400 kept offset %d recorded %v, want the first delivery (10)", got.Position().Offset, got.RecordedOn())
	}

	var applied uint64
	if err := conn.QueryRow(ctx, "SELECT count() FROM audit_schema_migrations").Scan(&applied); err != nil {
		t.Fatal(err)
	}
	if applied != 1 {
		t.Errorf("migrations recorded = %d, want 1", applied)
	}
}

// rawCount counts the copied rows without FINAL. (It may already be below the three legacy rows: ReplacingMergeTree
// collapses duplicates within one inserted block, and INSERT ... SELECT can be one block.)
func rawCount(t *testing.T, conn ch.Conn) uint64 {
	t.Helper()
	var n uint64
	if err := conn.QueryRow(context.Background(),
		"SELECT count() FROM audit_events_v2 WHERE subject_id = 'subject-legacy'").Scan(&n); err != nil {
		t.Fatal(err)
	}
	return n
}

func testSearchFiltersAndPages(t *testing.T) {
	writer, reader := setup(t)
	ctx := context.Background()

	var entries []audit.Entry
	for i := range 5 {
		// Two events share a timestamp, so the cursor must break the tie on event id.
		occurred := base.Add(time.Duration(min(i, 3)) * time.Minute)
		entries = append(entries, entry(t, 100+i, "subject-page", "kyc.customer-updated.v1", occurred, int64(i)))
	}
	entries = append(entries,
		entry(t, 200, "subject-other", "kyc.customer-updated.v1", base, 50),
		entry(t, 201, "subject-page", "wallet.opened.v1", base.Add(time.Hour), 51))
	if err := writer.Append(ctx, entries); err != nil {
		t.Fatal(err)
	}

	queries := application.NewQueries(reader)
	var ids []string
	cursor := ""
	for {
		page, err := queries.Search(ctx, application.SearchRequest{SubjectID: "subject-page", Source: "kyc", Limit: 2, Cursor: cursor})
		if err != nil {
			t.Fatal(err)
		}
		for _, e := range page.Items {
			ids = append(ids, e.EventID()[len(e.EventID())-3:])
		}
		if page.NextCursor == "" {
			break
		}
		cursor = page.NextCursor
	}
	if got, want := strings.Join(ids, ","), "104,103,102,101,100"; got != want {
		t.Errorf("paged ids = %s, want %s", got, want)
	}

	byName, err := reader.Find(ctx, application.StoreQuery{SubjectID: "subject-page", EventName: "wallet.opened.v1", Limit: 10})
	if err != nil || len(byName) != 1 {
		t.Errorf("by event name: %d rows, %v", len(byName), err)
	}

	window, err := reader.Find(ctx, application.StoreQuery{
		SubjectID: "subject-page", From: base.Add(time.Minute), To: base.Add(3 * time.Minute), Limit: 10,
	})
	if err != nil || len(window) != 2 {
		t.Errorf("time window: %d rows, %v; want 2", len(window), err)
	}
}

func testUsersAreAppendOnly(t *testing.T) {
	writer, _ := setup(t)
	ctx := context.Background()
	if err := writer.Append(ctx, []audit.Entry{entry(t, 300, "subject-locked", "kyc.customer-created.v1", base, 1)}); err != nil {
		t.Fatal(err)
	}

	denied := map[string][]string{
		"audit_writer": {
			"ALTER TABLE audit_events_v2 DELETE WHERE subject_id = 'subject-locked'",
			"ALTER TABLE audit_events_v2 UPDATE event_name = 'x' WHERE subject_id = 'subject-locked'",
			"DELETE FROM audit_events_v2 WHERE subject_id = 'subject-locked'",
			"TRUNCATE TABLE audit_events_v2",
			"DROP TABLE audit_events_v2",
			"DROP TABLE audit_events",
			"OPTIMIZE TABLE audit_events_v2 FINAL",
		},
		"audit_reader": {
			"INSERT INTO audit_events_v2 (event_id) VALUES (generateUUIDv4())",
			"TRUNCATE TABLE audit_events_v2",
		},
	}

	for user, statements := range denied {
		opts := server.Writer()
		if user == "audit_reader" {
			opts = server.Reader()
		}
		conn, err := ch.Open(&ch.Options{Addr: []string{opts.Addr},
			Auth: ch.Auth{Database: opts.Database, Username: opts.Username, Password: opts.Password}})
		if err != nil {
			t.Fatal(err)
		}

		for _, sql := range statements {
			var legacy uint8
			if strings.HasSuffix(sql, " audit_events") {
				if err := conn.QueryRow(ctx, "EXISTS TABLE audit_events").Scan(&legacy); err != nil {
					t.Fatal(err)
				}
				if legacy == 0 {
					continue // no version 1 table on this server (the replicated suite)
				}
			}
			err := conn.Exec(ctx, sql)
			if err == nil || !strings.Contains(err.Error(), "ACCESS_DENIED") && !strings.Contains(err.Error(), "Not enough privileges") {
				t.Errorf("%s: %q was not denied: %v", user, sql, err)
			}
		}
		_ = conn.Close()
	}
}

func testReady(t *testing.T) {
	writer, _ := setup(t)
	if err := writer.Ready(context.Background()); err != nil {
		t.Errorf("Ready after Migrate: %v", err)
	}
}
