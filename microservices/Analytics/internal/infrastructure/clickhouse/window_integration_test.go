//go:build integration

package clickhouse_test

import (
	"context"
	"fmt"
	"testing"
	"time"

	ch "github.com/ClickHouse/clickhouse-go/v2"
	"github.com/google/uuid"

	"github.com/rabbicse/aspdotnetcore-ddd-cleanarchitecture-microservices/microservices/Analytics/internal/application"
	"github.com/rabbicse/aspdotnetcore-ddd-cleanarchitecture-microservices/microservices/Analytics/internal/domain/facts"
	"github.com/rabbicse/aspdotnetcore-ddd-cleanarchitecture-microservices/microservices/Analytics/internal/testsupport"
)

// The recent refresh rewrites only the last testsupport.RecentDays (2) days and reads 4 days of facts; the full
// rebuild rewrites everything. These scenarios use days relative to today, so they mean the same on any date.
func TestRecentWindowAndFullRebuild(t *testing.T) {
	now := time.Now().UTC()
	if now.Hour() == 23 && now.Minute() >= 50 {
		t.Skip("too close to midnight UTC: the refreshes and the test could disagree on today")
	}
	today := now.Truncate(24 * time.Hour)
	day := func(n int) time.Time { return today.AddDate(0, 0, -n) }

	server := testsupport.StartClickHouse(t)
	writer := open(t, server.Writer())
	reader := open(t, server.Reader())
	ctx := context.Background()
	if err := writer.Migrate(ctx); err != nil {
		t.Fatal(err)
	}

	var n int
	next := func() int { n++; return 9000 + n }
	request := func(transfer string, at time.Time) facts.TransferRequest {
		return facts.TransferRequest{Envelope: env(t, next(), "wallet.transfer-screening-requested.v1", at),
			TransferID: transfer, SenderWalletID: wal1, SenderCustomerID: cust1, RecipientWalletID: wal2,
			RecipientCustomerID: cust2, Amount: 1000, Currency: "BDT"}
	}
	completed := func(transfer string, at time.Time) facts.WalletOperation {
		return facts.WalletOperation{Envelope: env(t, next(), "wallet.transfer-completed.v1", at),
			Operation: facts.OperationTransferCompleted, WalletID: wal1, CustomerID: cust1, OperationID: transfer,
			CounterpartyWalletID: wal2, CounterpartyCustomerID: cust2, Amount: 1000, Currency: "BDT"}
	}
	customer := func(name, id string, at time.Time) facts.CustomerEvent {
		return facts.CustomerEvent{Envelope: env(t, next(), name, at), CustomerID: id, Status: "Pending"}
	}
	appendBatch := func(b facts.Batch) {
		t.Helper()
		if err := writer.Append(ctx, b); err != nil {
			t.Fatal(err)
		}
	}
	// transfers returns "outcome:count" per day of the range.
	transfers := func(from, to time.Time) string {
		t.Helper()
		out := ""
		for d := from; !d.After(to); d = d.AddDate(0, 0, 1) {
			rows, err := reader.TransferOutcomes(ctx, application.Filter{Range: application.Range{From: d, To: d}})
			if err != nil {
				t.Fatal(err)
			}
			for _, r := range rows {
				out += fmt.Sprintf("%s %s:%d ", d.Format("01-02"), r.Outcome, r.Count)
			}
		}
		return out
	}
	kyc := func(d time.Time) string {
		t.Helper()
		days, _, err := reader.KycFunnel(ctx, application.Range{From: d, To: d})
		if err != nil {
			t.Fatal(err)
		}
		if len(days) == 0 {
			return "none"
		}
		return fmt.Sprintf("registered %d verified %d pending %d", days[0].Registered, days[0].Verified, days[0].Pending)
	}

	const (
		inside, outside, resent = "cccccccc-1111-4000-8000-000000000001", "cccccccc-1111-4000-8000-000000000002", "cccccccc-1111-4000-8000-000000000003"
		lateCustomer            = "aaaaaaaa-1111-4000-8000-000000000001"
	)

	// Requests: one yesterday (inside the window), one 5 days ago (outside the window and the facts it reads), and
	// one 3 days ago re-sent under a new event id yesterday. A customer registered 5 days ago.
	appendBatch(facts.Batch{
		TransferRequests: []facts.TransferRequest{
			request(inside, day(1).Add(10*time.Hour)),
			request(outside, day(5).Add(10*time.Hour)),
			request(resent, day(3).Add(10*time.Hour)),
			request(resent, day(1).Add(11*time.Hour)),
		},
		CustomerEvents: []facts.CustomerEvent{customer("kyc.customer-created.v1", lateCustomer, day(5).Add(9*time.Hour))},
	})
	server.Refresh(t)
	before := transfers(day(6), today)
	want := fmt.Sprintf("%s pending:1 %s pending:1 %s pending:1 ",
		day(5).Format("01-02"), day(3).Format("01-02"), day(1).Format("01-02"))
	if before != want || kyc(day(5)) != "registered 1 verified 0 pending 1" {
		t.Fatalf("before the outcomes:\n got %s| kyc %s\nwant %s", before, kyc(day(5)), want)
	}

	t.Run("a re-sent request stays on its first day", func(t *testing.T) {
		server.RefreshRecent(t)
		if got := transfers(day(6), today); got != before {
			t.Errorf("after a recent refresh: %s\nwant %s", got, before)
		}
	})

	// The outcomes arrive today: the inside transfer's after 14 h, the outside one's and the customer's decision
	// after 5 days.
	appendBatch(facts.Batch{
		WalletOperations: []facts.WalletOperation{completed(inside, today.Add(time.Minute)), completed(outside, today.Add(time.Minute))},
		CustomerEvents:   []facts.CustomerEvent{customer("kyc.customer-verified.v1", lateCustomer, today.Add(time.Minute))},
	})

	t.Run("a late outcome inside the window updates its request's day at the next recent refresh", func(t *testing.T) {
		server.RefreshRecent(t)
		rows, err := reader.TransferOutcomes(ctx, application.Filter{Range: application.Range{From: day(1), To: day(1)}})
		if err != nil {
			t.Fatal(err)
		}
		got := map[string]application.TransferOutcomeRow{}
		for _, r := range rows {
			got[r.Outcome] = r
		}
		if len(rows) != 2 || got["completed"].Count != 1 || got["pending"].Count != 1 {
			t.Fatalf("yesterday = %+v, want the inside transfer completed and the re-sent one still pending", rows)
		}
		wantSeconds := today.Add(time.Minute).Sub(day(1).Add(10 * time.Hour)).Seconds()
		if a := got["completed"].Decision.AvgSeconds; a == nil || *a != wantSeconds {
			t.Errorf("time to decision = %v, want %v", a, wantSeconds)
		}
	})

	t.Run("a late outcome outside the window waits for the full rebuild and is never counted elsewhere", func(t *testing.T) {
		// The recent refresh cannot see the request, so it leaves the outcome out: day 5 still says pending (its
		// rows are the full rebuild's), and nothing is counted today.
		if got := transfers(day(5), day(5)); got != day(5).Format("01-02")+" pending:1 " {
			t.Errorf("5 days ago after a recent refresh = %q", got)
		}
		if got := transfers(day(2), today); got != fmt.Sprintf("%s completed:1 %s pending:1 ", day(1).Format("01-02"), day(1).Format("01-02")) {
			t.Errorf("recent days = %q, want only yesterday's two transfers", got)
		}
		if got := kyc(day(5)); got != "registered 1 verified 0 pending 1" {
			t.Errorf("kyc cohort 5 days ago after a recent refresh = %q", got)
		}

		server.RefreshFull(t)
		if got := transfers(day(5), day(5)); got != day(5).Format("01-02")+" completed:1 " {
			t.Errorf("5 days ago after the full rebuild = %q", got)
		}
		if got := kyc(day(5)); got != "registered 1 verified 1 pending 0" {
			t.Errorf("kyc cohort 5 days ago after the full rebuild = %q", got)
		}
	})

	t.Run("the full rebuild and the recent refresh agree", func(t *testing.T) {
		snapshot := func() string {
			return fmt.Sprintf("%s| kyc %s", transfers(day(6), today), kyc(day(5)))
		}
		server.RefreshFull(t)
		full := snapshot()
		server.RefreshRecent(t)
		if recent := snapshot(); recent != full {
			t.Errorf("after the full rebuild:   %s\nafter a recent refresh: %s", full, recent)
		}
		want := fmt.Sprintf("%s completed:1 %s pending:1 %s completed:1 %s pending:1 | kyc registered 1 verified 1 pending 0",
			day(5).Format("01-02"), day(3).Format("01-02"), day(1).Format("01-02"), day(1).Format("01-02"))
		if full != want {
			t.Errorf("got  %s\nwant %s", full, want)
		}
	})

	t.Run("a recent refresh reads only recent facts", func(t *testing.T) {
		testBoundedWork(t, server, today)
	})
}

// testBoundedWork inserts 300,000 top-ups from 60 to 90 days ago, then runs each view's own query (as_select) the way
// the refresh does and compares the rows ClickHouse read: the recent query must skip the old facts, the full one
// must read them.
func testBoundedWork(t *testing.T, server testsupport.ClickHouse, today time.Time) {
	ctx := context.Background()
	admin := server.Conn(t, "admin")
	const old = 300_000
	if err := admin.Exec(ctx, fmt.Sprintf(`INSERT INTO analytics.wallet_operations
		(event_id, event_name, operation, wallet_id, customer_id, operation_id, counterparty_wallet_id,
		 counterparty_customer_id, amount, currency, reason_code, occurred_on, recorded_on)
		SELECT generateUUIDv4(number), 'wallet.topped-up.v1', 'top-up', generateUUIDv4(), generateUUIDv4(),
		       generateUUIDv4(number + %[1]d), generateUUIDv4(), generateUUIDv4(), 100, 'BDT', '',
		       toDateTime64('%[2]s', 3, 'UTC') - toIntervalSecond(number * 8), now64(3, 'UTC')
		FROM numbers(%[1]d)`, old, today.AddDate(0, 0, -60).Format("2006-01-02 15:04:05"))); err != nil {
		t.Fatal(err)
	}

	readRows := func(view string) uint64 {
		t.Helper()
		var query string
		if err := admin.QueryRow(ctx, "SELECT as_select FROM system.tables WHERE database = ? AND name = ?",
			testsupport.DailyDatabase, view).Scan(&query); err != nil || query == "" {
			t.Fatalf("as_select of %s: %q %v", view, query, err)
		}
		id := uuid.NewString()
		rows, err := admin.Query(ch.Context(ctx, ch.WithQueryID(id)), query)
		if err != nil {
			t.Fatal(err)
		}
		for rows.Next() {
		}
		rows.Close()
		if err := rows.Err(); err != nil {
			t.Fatal(err)
		}
		if err := admin.Exec(ctx, "SYSTEM FLUSH LOGS"); err != nil {
			t.Fatal(err)
		}
		var read uint64
		if err := admin.QueryRow(ctx, "SELECT read_rows FROM system.query_log WHERE query_id = ? AND type = 'QueryFinish'",
			id).Scan(&read); err != nil {
			t.Fatal(err)
		}
		return read
	}

	recent, full := readRows("daily_volumes_mv"), readRows("daily_volumes_full_mv")
	t.Logf("rows read: recent refresh %d, full rebuild %d (%d old facts)", recent, full, old)
	if full < old {
		t.Errorf("the full rebuild read %d rows, fewer than the %d facts", full, old)
	}
	if recent > old/10 {
		t.Errorf("the recent refresh read %d rows of %d old facts: not bounded by recent data", recent, old)
	}

	// The refresh itself (not just its query) still works with the old facts there.
	server.Refresh(t)
}
