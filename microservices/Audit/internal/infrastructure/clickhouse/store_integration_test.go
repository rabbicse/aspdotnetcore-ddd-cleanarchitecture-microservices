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
	e, err := audit.NewEntry(audit.NewEntryParams{
		EventID:    fmt.Sprintf("00000000-0000-4000-8000-%012d", id),
		EventName:  name,
		SubjectID:  subject,
		OccurredOn: occurred,
		RecordedOn: occurred.Add(time.Second),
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

	t.Run("append then read back", testAppendThenGet)
	t.Run("a redelivered event is stored once", testRedeliveryIsIdempotent)
	t.Run("search filters and pages newest first", testSearchFiltersAndPages)
	t.Run("the services cannot change or delete rows", testUsersAreAppendOnly)
	t.Run("ready after migrating", testReady)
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
	first := entry(t, 2, "subject-dup", "kyc.customer-created.v1", base, 10)
	// The same event read again later from another offset, as after a rebalance.
	again := entry(t, 2, "subject-dup", "kyc.customer-created.v1", base, 99)

	for _, e := range []audit.Entry{first, again} {
		if err := writer.Append(ctx, []audit.Entry{e}); err != nil {
			t.Fatal(err)
		}
	}

	items, err := reader.Find(ctx, application.StoreQuery{SubjectID: "subject-dup", Limit: 10})
	if err != nil {
		t.Fatal(err)
	}
	if len(items) != 1 {
		t.Fatalf("rows = %d, want 1", len(items))
	}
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
			"ALTER TABLE audit_events DELETE WHERE subject_id = 'subject-locked'",
			"ALTER TABLE audit_events UPDATE event_name = 'x' WHERE subject_id = 'subject-locked'",
			"DELETE FROM audit_events WHERE subject_id = 'subject-locked'",
			"TRUNCATE TABLE audit_events",
			"DROP TABLE audit_events",
		},
		"audit_reader": {
			"INSERT INTO audit_events (event_id) VALUES (generateUUIDv4())",
			"TRUNCATE TABLE audit_events",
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
