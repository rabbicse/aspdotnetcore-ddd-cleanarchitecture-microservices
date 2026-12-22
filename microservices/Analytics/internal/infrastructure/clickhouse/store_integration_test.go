//go:build integration

package clickhouse_test

import (
	"context"
	"fmt"
	"strings"
	"testing"
	"time"

	"github.com/rabbicse/aspdotnetcore-ddd-cleanarchitecture-microservices/microservices/Analytics/internal/application"
	"github.com/rabbicse/aspdotnetcore-ddd-cleanarchitecture-microservices/microservices/Analytics/internal/domain/facts"
	"github.com/rabbicse/aspdotnetcore-ddd-cleanarchitecture-microservices/microservices/Analytics/internal/infrastructure/clickhouse"
	"github.com/rabbicse/aspdotnetcore-ddd-cleanarchitecture-microservices/microservices/Analytics/internal/testsupport"
)

var (
	day1 = time.Date(2026, 12, 16, 9, 0, 0, 0, time.UTC)
	day2 = time.Date(2026, 12, 17, 9, 0, 0, 0, time.UTC)
	all  = application.Range{From: day1.Truncate(24 * time.Hour), To: day2.Truncate(24 * time.Hour)}
)

func id(n int) string { return fmt.Sprintf("00000000-0000-4000-8000-%012d", n) }

func env(t *testing.T, eventID int, name string, at time.Time) facts.Envelope {
	t.Helper()
	e, err := facts.NewEnvelope(id(eventID), name, at, at.Add(time.Second))
	if err != nil {
		t.Fatal(err)
	}
	return e
}

func open(t *testing.T, o clickhouse.Options) *clickhouse.Store {
	t.Helper()
	s, err := clickhouse.Open(context.Background(), o)
	if err != nil {
		t.Fatal(err)
	}
	t.Cleanup(func() { _ = s.Close() })
	return s
}

// One server for every scenario; the scenarios run in order and build on each other's data.
func TestClickHouseStore(t *testing.T) {
	testStore(t, testsupport.StartClickHouse(t), false)
}

// The ha overlay: the same scenarios on Replicated databases (one replica, embedded Keeper). Every table is a
// Replicated*MergeTree, the refreshable views run there too, and a retried insert is dropped by its token.
func TestClickHouseStoreOnReplicatedDatabases(t *testing.T) {
	testStore(t, testsupport.StartReplicatedClickHouse(t), true)
}

func testStore(t *testing.T, server testsupport.ClickHouse, replicated bool) {
	writer := open(t, server.Writer())
	reader := open(t, server.Reader())
	ctx := context.Background()

	if err := reader.Ready(ctx); err == nil {
		t.Error("ready before the consumer migrated")
	}
	for range 2 { // safe to repeat
		if err := writer.Migrate(ctx); err != nil {
			t.Fatal(err)
		}
	}
	if err := reader.Ready(ctx); err != nil {
		t.Fatalf("Ready after Migrate: %v", err)
	}

	t.Run("the aggregates add up the facts", func(t *testing.T) { testAggregates(t, server, writer, reader) })
	t.Run("a redelivery or a republished fact never double counts", func(t *testing.T) { testIdempotency(t, server, writer, reader) })
	t.Run("the facts are append only for the services", func(t *testing.T) { testGrants(t, server) })
	t.Run("a verified customer without a wallet is found from the facts", func(t *testing.T) { testOnboarding(t, writer, reader) })
	t.Run("the tables match the database engine", func(t *testing.T) { testEngines(t, server, replicated) })
	if replicated {
		t.Run("a retried insert is deduplicated", func(t *testing.T) { testRetriedInsert(t, server, writer) })
	}
}

func testEngines(t *testing.T, server testsupport.ClickHouse, replicated bool) {
	rows, err := server.Conn(t, "admin").Query(context.Background(),
		"SELECT database, name, engine FROM system.tables WHERE database IN ('analytics', 'analytics_daily')")
	if err != nil {
		t.Fatal(err)
	}
	defer rows.Close()
	var tables int
	for rows.Next() {
		var database, name, engine string
		if err := rows.Scan(&database, &name, &engine); err != nil {
			t.Fatal(err)
		}
		if !strings.HasSuffix(engine, "MergeTree") {
			continue // views and refreshable materialized views
		}
		tables++
		if strings.HasPrefix(engine, "Replicated") != replicated {
			t.Errorf("%s.%s is %s (replicated database: %v)", database, name, engine, replicated)
		}
	}
	if tables != 6+len(clickhouse.Aggregates) {
		t.Errorf("tables = %d", tables)
	}
}

// testRetriedInsert: the consumer retries a failed batch with a new recorded_on; on a replicated table the retry
// adds no rows at all (its deduplication token matches), so even a read without FINAL sees each event once.
func testRetriedInsert(t *testing.T, server testsupport.ClickHouse, writer *clickhouse.Store) {
	ctx := context.Background()
	const cust = "aaaaaaaa-0000-4000-8000-000000000009"
	for _, recorded := range []time.Duration{time.Second, time.Minute} {
		var b facts.Batch
		for i := range 3 {
			e, err := facts.NewEnvelope(id(900+i), "kyc.customer-updated.v1", day1, day1.Add(recorded))
			if err != nil {
				t.Fatal(err)
			}
			b.CustomerEvents = append(b.CustomerEvents, facts.CustomerEvent{Envelope: e, CustomerID: cust})
		}
		if err := writer.Append(ctx, b); err != nil {
			t.Fatal(err)
		}
	}
	var raw uint64
	if err := server.Conn(t, "admin").QueryRow(ctx,
		"SELECT count() FROM analytics.customer_events WHERE customer_id = toUUID(?)", cust).Scan(&raw); err != nil {
		t.Fatal(err)
	}
	if raw != 3 {
		t.Errorf("rows without FINAL = %d, want 3 (the retry dropped by its token)", raw)
	}
}

// testOnboarding runs after the storyline: cust1 was verified and has wal1. A customer verified later with no
// wallet.opened.v1 is the gap, counted once however often its verification is delivered, until its wallet opens.
func testOnboarding(t *testing.T, writer, reader *clickhouse.Store) {
	ctx := context.Background()
	const cust4 = "aaaaaaaa-0000-4000-8000-000000000004"
	const wal4 = "bbbbbbbb-0000-4000-8000-000000000004"
	verifiedAt := day2.Add(time.Hour)
	assert := func(before time.Time, want uint64, wantOldest *time.Time) {
		t.Helper()
		got, err := reader.VerifiedWithoutWallet(ctx, before)
		if err != nil {
			t.Fatal(err)
		}
		if got.WithoutWallet != want || (wantOldest == nil) != (got.OldestVerifiedOn == nil) ||
			(wantOldest != nil && !got.OldestVerifiedOn.Equal(*wantOldest)) {
			t.Fatalf("VerifiedWithoutWallet(%v) = %d, %v; want %d, %v", before, got.WithoutWallet, got.OldestVerifiedOn, want, wantOldest)
		}
	}

	assert(day2.Add(48*time.Hour), 0, nil) // the storyline's verified customer has its wallet

	verified := facts.CustomerEvent{Envelope: env(t, 80, "kyc.customer-verified.v1", verifiedAt), CustomerID: cust4}
	again := facts.CustomerEvent{Envelope: env(t, 81, "kyc.customer-verified.v1", verifiedAt.Add(time.Hour)), CustomerID: cust4}
	for range 2 { // a redelivery changes nothing
		if err := writer.Append(ctx, facts.Batch{CustomerEvents: []facts.CustomerEvent{verified, again}}); err != nil {
			t.Fatal(err)
		}
	}

	assert(verifiedAt.Add(-time.Second), 0, nil) // not waiting long enough yet
	assert(verifiedAt, 1, &verifiedAt)           // from the first verification, counted once
	assert(day2.Add(48*time.Hour), 1, &verifiedAt)

	opened := facts.WalletOperation{Envelope: env(t, 82, "wallet.opened.v1", verifiedAt.Add(2*time.Hour)),
		Operation: facts.OperationWalletOpened, WalletID: wal4, CustomerID: cust4, OperationID: wal4,
		CounterpartyWalletID: facts.ZeroUUID, CounterpartyCustomerID: facts.ZeroUUID}
	if err := writer.Append(ctx, facts.Batch{WalletOperations: []facts.WalletOperation{opened}}); err != nil {
		t.Fatal(err)
	}
	assert(day2.Add(48*time.Hour), 0, nil)
}

const (
	cust1, cust2, cust3 = "aaaaaaaa-0000-4000-8000-000000000001", "aaaaaaaa-0000-4000-8000-000000000002", "aaaaaaaa-0000-4000-8000-000000000003"
	wal1, wal2          = "bbbbbbbb-0000-4000-8000-000000000001", "bbbbbbbb-0000-4000-8000-000000000002"
	tr1, tr2, tr3       = "cccccccc-0000-4000-8000-000000000001", "cccccccc-0000-4000-8000-000000000002", "cccccccc-0000-4000-8000-000000000003"
	wd1, wd2, wd3       = "dddddddd-0000-4000-8000-000000000001", "dddddddd-0000-4000-8000-000000000002", "dddddddd-0000-4000-8000-000000000003"
	top1, top2          = "eeeeeeee-0000-4000-8000-000000000001", "eeeeeeee-0000-4000-8000-000000000002"
	po1, po2            = "ffffffff-0000-4000-8000-000000000001", "ffffffff-0000-4000-8000-000000000002"
	sc1, sc2            = "99999999-0000-4000-8000-000000000001", "99999999-0000-4000-8000-000000000002"
	zero                = facts.ZeroUUID
)

// storyline is a small version of the six core cases: three customers (one verified after 4 s, one rejected after
// 10 s, one pending), two wallets, two top-ups, three transfers (completed after 2 s, rejected after 6 s, pending)
// and three withdrawals (paid after 30 s in 3 attempts, declined after 60 s, pending).
func storyline(t *testing.T) facts.Batch {
	op := func(n int, name, kind, w, c, opID, cw, cc string, amount int64, reason string, at time.Time) facts.WalletOperation {
		currency := "BDT"
		return facts.WalletOperation{Envelope: env(t, n, name, at), Operation: kind, WalletID: w, CustomerID: c,
			OperationID: opID, CounterpartyWalletID: cw, CounterpartyCustomerID: cc, Amount: amount, Currency: currency,
			ReasonCode: reason}
	}
	return facts.Batch{
		CustomerEvents: []facts.CustomerEvent{
			{Envelope: env(t, 1, "kyc.customer-created.v1", day1), CustomerID: cust1, Status: "Pending"},
			{Envelope: env(t, 2, "kyc.customer-verified.v1", day1.Add(4*time.Second)), CustomerID: cust1},
			{Envelope: env(t, 3, "kyc.customer-created.v1", day1), CustomerID: cust2, Status: "Pending"},
			{Envelope: env(t, 4, "kyc.customer-rejected.v1", day1.Add(10*time.Second)), CustomerID: cust2},
			{Envelope: env(t, 5, "kyc.customer-created.v1", day2), CustomerID: cust3, Status: "Pending"},
			{Envelope: env(t, 6, "kyc.customer-document-uploaded.v1", day2), CustomerID: cust3, DocumentKind: "Selfie"},
		},
		WalletOperations: []facts.WalletOperation{
			op(20, "wallet.opened.v1", facts.OperationWalletOpened, wal1, cust1, wal1, zero, zero, 0, "", day1),
			op(21, "wallet.opened.v1", facts.OperationWalletOpened, wal2, cust2, wal2, zero, zero, 0, "", day1),
			op(22, "wallet.topped-up.v1", facts.OperationTopUp, wal1, cust1, top1, zero, zero, 100000, "", day1),
			op(23, "wallet.topped-up.v1", facts.OperationTopUp, wal1, cust1, top2, zero, zero, 50000, "", day2),
			op(24, "wallet.transfer-completed.v1", facts.OperationTransferCompleted, wal1, cust1, tr1, wal2, cust2, 2500, "", day2.Add(2*time.Second)),
			op(25, "wallet.transfer-rejected.v1", facts.OperationTransferRejected, wal1, cust1, tr2, zero, zero, 9000000, "amount-over-limit", day2.Add(6*time.Second)),
			op(26, "wallet.withdrawal-completed.v1", facts.OperationWithdrawalCompleted, wal1, cust1, wd1, zero, zero, 7000, "", day2.Add(31*time.Second)),
			op(27, "wallet.withdrawal-failed.v1", facts.OperationWithdrawalFailed, wal1, cust1, wd2, zero, zero, 8000, "bank-declined", day2.Add(61*time.Second)),
		},
		TransferRequests: []facts.TransferRequest{
			{Envelope: env(t, 40, "wallet.transfer-screening-requested.v1", day2), TransferID: tr1, SenderWalletID: wal1, SenderCustomerID: cust1, RecipientWalletID: wal2, RecipientCustomerID: cust2, Amount: 2500, Currency: "BDT"},
			{Envelope: env(t, 41, "wallet.transfer-screening-requested.v1", day2), TransferID: tr2, SenderWalletID: wal1, SenderCustomerID: cust1, RecipientWalletID: wal2, RecipientCustomerID: cust2, Amount: 9000000, Currency: "BDT"},
			{Envelope: env(t, 42, "wallet.transfer-screening-requested.v1", day2), TransferID: tr3, SenderWalletID: wal1, SenderCustomerID: cust1, RecipientWalletID: wal2, RecipientCustomerID: cust2, Amount: 100, Currency: "BDT"},
		},
		PayoutRequests: []facts.PayoutRequest{
			{Envelope: env(t, 50, "wallet.payout-requested.v1", day2), WithdrawalID: wd1, WalletID: wal1, Amount: 7000, Currency: "BDT"},
			{Envelope: env(t, 51, "wallet.payout-requested.v1", day2), WithdrawalID: wd2, WalletID: wal1, Amount: 8000, Currency: "BDT"},
			{Envelope: env(t, 52, "wallet.payout-requested.v1", day2), WithdrawalID: wd3, WalletID: wal1, Amount: 9000, Currency: "BDT"},
		},
		PayoutResults: []facts.PayoutResult{
			{Envelope: env(t, 60, "payout.succeeded.v1", day2.Add(30*time.Second)), PayoutID: po1, WithdrawalID: wd1, Outcome: facts.PayoutSucceeded, Attempts: 3},
			{Envelope: env(t, 61, "payout.failed.v1", day2.Add(60*time.Second)), PayoutID: po2, WithdrawalID: wd2, Outcome: facts.PayoutFailed, Attempts: 1, ReasonCode: "bank-declined"},
		},
		ScreeningResults: []facts.ScreeningResult{
			{Envelope: env(t, 70, "screening.transfer-cleared.v1", day2.Add(time.Second)), ScreeningID: sc1, SubjectKind: facts.SubjectTransfer, SubjectID: tr1, Outcome: facts.ScreeningCleared},
			{Envelope: env(t, 71, "screening.transfer-flagged.v1", day2.Add(5*time.Second)), ScreeningID: sc2, SubjectKind: facts.SubjectTransfer, SubjectID: tr2, Outcome: facts.ScreeningFlagged, ReasonCode: "amount-over-limit"},
		},
	}
}

func testAggregates(t *testing.T, server testsupport.ClickHouse, writer, reader *clickhouse.Store) {
	ctx := context.Background()
	if err := writer.Append(ctx, storyline(t)); err != nil {
		t.Fatal(err)
	}
	server.Refresh(t)
	assertStoryline(t, reader)
}

func assertStoryline(t *testing.T, reader *clickhouse.Store) {
	t.Helper()
	ctx := context.Background()
	f := application.Filter{Range: all}

	volumes, err := reader.Volumes(ctx, f)
	if err != nil {
		t.Fatal(err)
	}
	got := map[string]string{}
	for _, v := range volumes {
		got[v.Day+" "+v.Operation] = fmt.Sprintf("%d/%d", v.Count, v.Amount)
	}
	want := map[string]string{
		"2026-12-16 wallet-opened": "2/0", "2026-12-16 top-up": "1/100000", "2026-12-17 top-up": "1/50000",
		"2026-12-17 transfer": "1/2500", "2026-12-17 withdrawal": "1/7000",
	}
	if fmt.Sprint(got) != fmt.Sprint(want) {
		t.Errorf("volumes = %v\nwant      %v", got, want)
	}

	transfers, err := reader.TransferOutcomes(ctx, f)
	if err != nil {
		t.Fatal(err)
	}
	byOutcome := map[string]application.TransferOutcomeRow{}
	for _, r := range transfers {
		byOutcome[r.Outcome] = r
	}
	if r := byOutcome["completed"]; r.Count != 1 || r.Amount != 2500 || r.Decision.AvgSeconds == nil || *r.Decision.AvgSeconds != 2 {
		t.Errorf("completed = %+v", r)
	}
	if r := byOutcome["rejected"]; r.Count != 1 || r.ReasonCode != "amount-over-limit" || *r.Decision.P50Seconds != 6 {
		t.Errorf("rejected = %+v", r)
	}
	if r := byOutcome["pending"]; r.Count != 1 || r.Amount != 100 || r.Decision.AvgSeconds != nil {
		t.Errorf("pending = %+v (a pending transfer has no decision time)", r)
	}

	days, decision, err := reader.KycFunnel(ctx, all)
	if err != nil {
		t.Fatal(err)
	}
	if len(days) != 2 || days[0].Registered != 2 || days[0].Verified != 1 || days[0].Rejected != 1 ||
		days[1].Registered != 1 || days[1].Pending != 1 {
		t.Errorf("kyc days = %+v", days)
	}
	if decision.AvgSeconds == nil || *decision.AvgSeconds != 7 {
		t.Errorf("time to decision = %+v, want an average of 7 s", decision)
	}

	payouts, err := reader.Payouts(ctx, f)
	if err != nil {
		t.Fatal(err)
	}
	byPayout := map[string]application.PayoutRow{}
	for _, r := range payouts {
		byPayout[r.Outcome] = r
	}
	if r := byPayout["succeeded"]; r.Count != 1 || r.Amount != 7000 || r.MaxAttempts != 3 || *r.AvgAttempts != 3 || *r.Latency.AvgSeconds != 30 {
		t.Errorf("succeeded = %+v", r)
	}
	if r := byPayout["failed"]; r.Count != 1 || r.ReasonCode != "bank-declined" || *r.Latency.P95Seconds != 60 {
		t.Errorf("failed = %+v", r)
	}
	if r := byPayout["pending"]; r.Count != 1 || r.Amount != 9000 || r.AvgAttempts != nil {
		t.Errorf("pending = %+v", r)
	}

	screenings, err := reader.Screenings(ctx, all)
	if err != nil {
		t.Fatal(err)
	}
	if len(screenings) != 2 || screenings[0].Outcome != "cleared" || screenings[1].ReasonCode != "amount-over-limit" {
		t.Errorf("screenings = %+v", screenings)
	}

	// A range or currency that matches nothing is empty, not an error.
	other := application.Filter{Range: all, Currency: "USD"}
	if v, err := reader.Volumes(ctx, other); err != nil || len(v) != 0 {
		t.Errorf("USD volumes = %v, %v", v, err)
	}
}

func testIdempotency(t *testing.T, server testsupport.ClickHouse, writer, reader *clickhouse.Store) {
	ctx := context.Background()
	b := storyline(t)

	// The whole batch redelivered (a crash before the offset commit), in separate inserts, so the copies sit in
	// separate parts and only FINAL collapses them...
	for range 2 {
		if err := writer.Append(ctx, b); err != nil {
			t.Fatal(err)
		}
	}
	// ...and the same facts published again under NEW event ids (a producer re-sending a request, a top-up event
	// replayed): the aggregates count business ids, so these do not count either.
	again := storyline(t)
	for i := range again.WalletOperations {
		again.WalletOperations[i].EventID = id(1000 + i)
	}
	for i := range again.TransferRequests {
		again.TransferRequests[i].EventID = id(2000 + i)
	}
	for i := range again.PayoutRequests {
		again.PayoutRequests[i].EventID = id(3000 + i)
	}
	for i := range again.CustomerEvents {
		again.CustomerEvents[i].EventID = id(4000 + i)
	}
	if err := writer.Append(ctx, again); err != nil {
		t.Fatal(err)
	}

	server.Refresh(t)
	assertStoryline(t, reader)

	// The facts themselves keep one row per event id.
	var rows uint64
	if err := server.Conn(t, "analytics_reader").QueryRow(ctx,
		"SELECT count() FROM analytics.wallet_operations FINAL").Scan(&rows); err != nil {
		t.Fatal(err)
	}
	if rows != uint64(2*len(b.WalletOperations)) { // the originals plus the copies under new ids
		t.Errorf("wallet_operations rows = %d, want %d", rows, 2*len(b.WalletOperations))
	}
}

func testGrants(t *testing.T, server testsupport.ClickHouse) {
	ctx := context.Background()
	denied := map[string][]string{
		"analytics_writer": {
			"ALTER TABLE analytics.wallet_operations DELETE WHERE 1",
			"ALTER TABLE analytics.wallet_operations UPDATE amount = 0 WHERE 1",
			"DELETE FROM analytics.wallet_operations WHERE 1",
			"TRUNCATE TABLE analytics.wallet_operations",
			"DROP TABLE analytics.wallet_operations",
			"OPTIMIZE TABLE analytics.wallet_operations FINAL",
			"CREATE TABLE default.elsewhere (a Int8) ENGINE = Memory",
		},
		"analytics_reader": {
			"INSERT INTO analytics.customer_events (event_id) VALUES (generateUUIDv4())",
			"INSERT INTO analytics_daily.daily_kyc_versions (day) VALUES (today())",
			"TRUNCATE TABLE analytics_daily.daily_kyc_versions",
			"DROP VIEW analytics_daily.daily_kyc_mv",
		},
	}
	for user, statements := range denied {
		conn := server.Conn(t, user)
		for _, sql := range statements {
			err := conn.Exec(ctx, sql)
			if err == nil || !strings.Contains(err.Error(), "ACCESS_DENIED") && !strings.Contains(err.Error(), "Not enough privileges") {
				t.Errorf("%s: %q was not denied: %v", user, sql, err)
			}
		}
	}
}
