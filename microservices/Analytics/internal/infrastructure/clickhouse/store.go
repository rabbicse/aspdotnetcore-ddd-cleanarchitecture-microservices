// Package clickhouse implements the analytics store (facts) and reader (daily aggregates) on ClickHouse.
package clickhouse

import (
	"context"
	"crypto/sha256"
	"database/sql"
	_ "embed"
	"encoding/hex"
	"errors"
	"fmt"
	"regexp"
	"strconv"
	"strings"
	"time"

	ch "github.com/ClickHouse/clickhouse-go/v2"
	"github.com/ClickHouse/clickhouse-go/v2/lib/driver"
	"github.com/google/uuid"

	"github.com/rabbicse/aspdotnetcore-ddd-cleanarchitecture-microservices/microservices/Analytics/internal/application"
	"github.com/rabbicse/aspdotnetcore-ddd-cleanarchitecture-microservices/microservices/Analytics/internal/domain/facts"
)

var (
	//go:embed facts.sql
	factsSQL string
	//go:embed daily.sql
	dailySQL string
)

var identifier = regexp.MustCompile(`^[a-z_][a-z0-9_]*$`)

// Options locate the two databases. Both must exist (devops/clickhouse/analytics-init.sh); Migrate creates the
// tables and views.
type Options struct {
	// Addr is host:port of the native protocol, e.g. clickhouse:9000, or a comma-separated list of the replicas of
	// one shard (clickhouse:9000,clickhouse-2:9000, the ha overlay): connections go round robin over the list and
	// skip a replica that does not answer.
	Addr          string
	Database      string // facts, e.g. analytics
	DailyDatabase string // aggregates, e.g. analytics_daily
	Username      string
	Password      string
	// RefreshEvery is how often the recent refresh rewrites the last RecentDays days (whole seconds, at least 1).
	RefreshEvery time.Duration
	// RecentDays is the recent window: how many days before today the recent refresh rewrites (default 7). An
	// outcome that arrives later than that after its request updates its day at the next full rebuild.
	RecentDays int
	// RebuildEvery is how often the full rebuild recomputes every day from all facts (whole seconds; default 24h).
	RebuildEvery time.Duration
}

// Store is the ClickHouse implementation of application.Store and application.Reader.
type Store struct {
	conn    driver.Conn
	facts   string
	daily   string
	every   int // seconds between recent refreshes
	window  int // days the recent refresh rewrites before today
	rebuild int // seconds between full rebuilds
}

// Aggregates are the daily aggregates daily.sql defines: each has a versions table, a recent and a full refreshable
// view, and a reading view of the same name.
var Aggregates = []string{"daily_volumes", "daily_transfers", "daily_kyc", "daily_payouts", "daily_screenings"}

var (
	_ application.Store  = (*Store)(nil)
	_ application.Reader = (*Store)(nil)
)

// Open connects and pings.
func Open(ctx context.Context, o Options) (*Store, error) {
	if !identifier.MatchString(o.Database) || !identifier.MatchString(o.DailyDatabase) {
		return nil, fmt.Errorf("database names %q and %q must be plain identifiers", o.Database, o.DailyDatabase)
	}
	every := int(o.RefreshEvery / time.Second)
	if every < 1 {
		every = 30
	}
	window := o.RecentDays
	if window < 1 {
		window = 7
	}
	rebuild := int(o.RebuildEvery / time.Second)
	if rebuild < 1 {
		rebuild = 24 * 60 * 60
	}

	conn, err := ch.Open(&ch.Options{
		Addr:             Addrs(o.Addr),
		ConnOpenStrategy: ch.ConnOpenRoundRobin,
		Auth:             ch.Auth{Database: o.Database, Username: o.Username, Password: o.Password},
		ClientInfo: ch.ClientInfo{
			Products: []struct{ Name, Version string }{{Name: "analytics", Version: "1.0"}},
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
	return &Store{conn: conn, facts: o.Database, daily: o.DailyDatabase, every: every, window: window,
		rebuild: rebuild}, nil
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

// mergeTreeEngine matches the engines facts.sql and daily.sql use.
var mergeTreeEngine = regexp.MustCompile(`ENGINE = (Replacing)?MergeTree\b`)

// Replicated rewrites a CREATE TABLE for a Replicated database: ReplacingMergeTree(v) becomes
// ReplicatedReplacingMergeTree(v) (MergeTree ReplicatedMergeTree), with no path arguments (the server's default,
// /clickhouse/tables/{uuid}/{shard} and {replica}, the same on every replica). A plain MergeTree in a Replicated
// database would be created on every replica but each would keep its own rows. Other statements are unchanged.
func Replicated(stmt string) string {
	return mergeTreeEngine.ReplaceAllString(stmt, "ENGINE = Replicated${1}MergeTree")
}

// replicated reports whether database has the Replicated engine (the ha overlay's analytics-init.sh creates both
// databases so on every replica; a single server keeps Atomic).
func (s *Store) replicated(ctx context.Context, database string) (bool, error) {
	var engine string
	if err := s.conn.QueryRow(ctx, "SELECT engine FROM system.databases WHERE name = ?", database).
		Scan(&engine); err != nil {
		return false, fmt.Errorf("migrate: read the engine of database %s: %w", database, err)
	}
	return engine == "Replicated", nil
}

// Statements returns the migration statements with the database names, intervals and windows filled in. A daily.sql
// statement with {mv} in it is emitted twice: as the recent refresh (suffix _mv) and as the full rebuild (_full_mv).
func (s *Store) Statements() []string {
	common := []string{"{facts}", s.facts, "{daily}", s.daily,
		"{seed_day}", fmt.Sprintf("arrayJoin(arrayMap(i -> toDate(now('UTC')) - i, range(%d)))", s.window+1)}
	recent := strings.NewReplacer(append(common, "{mv}", "_mv", "{every}", strconv.Itoa(s.every),
		"{first_day}", fmt.Sprintf("(toDate(now('UTC')) - %d)", s.window),
		"{read_from}", fmt.Sprintf("toDateTime(toDate(now('UTC')) - %d, 'UTC')", 2*s.window))...)
	full := strings.NewReplacer(append(common, "{mv}", "_full_mv", "{every}", strconv.Itoa(s.rebuild),
		"{first_day}", "toDate(0)",
		"{read_from}", "toDateTime(0, 'UTC')")...)

	out := split(recent.Replace(factsSQL))
	for _, stmt := range split(dailySQL) {
		out = append(out, recent.Replace(stmt))
		if strings.Contains(stmt, "{mv}") {
			out = append(out, full.Replace(stmt))
		}
	}
	return out
}

// Migrate creates the fact tables, the aggregate tables and the views. Only the consumer calls it; the API's user
// cannot create anything. Safe to repeat: tables are created if missing, views are recreated. It also replaces the
// first schema's objects (daily_X was an AggregatingMergeTree filled by daily_X_mv): those are dropped before the
// reading views take their names. Only derived data goes; the facts are never touched.
//
// On Replicated databases (the ha overlay) the tables are created as their Replicated variants, and every statement
// reaches the other replica through the database's DDL log in Keeper. The refreshable views then refresh on one
// replica at a time (ClickHouse coordinates them in a Replicated database) and append to replicated tables, so
// both replicas answer the same aggregates.
func (s *Store) Migrate(ctx context.Context) error {
	factsReplicated, err := s.replicated(ctx, s.facts)
	if err != nil {
		return err
	}
	dailyReplicated, err := s.replicated(ctx, s.daily)
	if err != nil {
		return err
	}

	stmts := s.Statements()
	facts := len(split(factsSQL))
	for i := range stmts {
		if (i < facts && factsReplicated) || (i >= facts && dailyReplicated) {
			stmts[i] = Replicated(stmts[i])
		}
	}
	for _, stmt := range stmts[:facts] {
		if err := s.conn.Exec(ctx, stmt); err != nil {
			return fmt.Errorf("migrate: %w\n%s", err, firstLine(stmt))
		}
	}
	if err := s.dropFirstSchema(ctx); err != nil {
		return err
	}
	for _, stmt := range stmts[facts:] {
		if err := s.conn.Exec(ctx, stmt); err != nil {
			return fmt.Errorf("migrate: %w\n%s", err, firstLine(stmt))
		}
	}
	return nil
}

// dropFirstSchema drops daily_X_mv and the table daily_X where daily_X is still a table, not a view.
func (s *Store) dropFirstSchema(ctx context.Context) error {
	for _, name := range Aggregates {
		var engine string
		err := s.conn.QueryRow(ctx, "SELECT engine FROM system.tables WHERE database = ? AND name = ?",
			s.daily, name).Scan(&engine)
		if err != nil && !errors.Is(err, sql.ErrNoRows) {
			return fmt.Errorf("migrate: inspect %s.%s: %w", s.daily, name, err)
		}
		if engine == "" || engine == "View" {
			continue
		}
		for _, stmt := range []string{"DROP VIEW IF EXISTS " + s.daily + "." + name + "_mv",
			"DROP TABLE IF EXISTS " + s.daily + "." + name} {
			if err := s.conn.Exec(ctx, stmt); err != nil {
				return fmt.Errorf("migrate: %w\n%s", err, stmt)
			}
		}
	}
	return nil
}

// split cuts a script into statements: comment lines go, and a statement ends with ";" at the end of a line.
func split(script string) []string {
	var out []string
	var b strings.Builder
	for _, line := range strings.Split(script, "\n") {
		trimmed := strings.TrimSpace(line)
		if strings.HasPrefix(trimmed, "--") {
			continue
		}
		b.WriteString(line)
		b.WriteByte('\n')
		if strings.HasSuffix(trimmed, ";") {
			if stmt := strings.TrimSuffix(strings.TrimSpace(b.String()), ";"); stmt != "" {
				out = append(out, stmt)
			}
			b.Reset()
		}
	}
	if stmt := strings.TrimSpace(b.String()); stmt != "" {
		out = append(out, stmt)
	}
	return out
}

func firstLine(s string) string {
	line, _, _ := strings.Cut(s, "\n")
	return line
}

// Ready reports whether ClickHouse answers and the consumer has migrated: the last reading view exists (as a view,
// not the first schema's table).
func (s *Store) Ready(ctx context.Context) error {
	if err := s.conn.Ping(ctx); err != nil {
		return err
	}
	var views uint64
	if err := s.conn.QueryRow(ctx, "SELECT count() FROM system.tables WHERE database = ? AND name = 'daily_screenings' "+
		"AND engine = 'View'", s.daily).Scan(&views); err != nil {
		return err
	}
	if views != 1 {
		return fmt.Errorf("view %s.daily_screenings does not exist yet", s.daily)
	}
	return nil
}

// Append inserts the batch, one insert per table. A failure part-way is retried as a whole by the caller; the
// tables collapse what was already inserted (ReplacingMergeTree keyed by event id, read with FINAL).
//
// Each insert carries a deduplication token made from its table and event ids, so the retry of an insert that did
// reach the server (the caller retries with a new recorded_on) is dropped whole by a ReplicatedReplacingMergeTree
// instead of adding a second copy of every row. A single server's MergeTree keeps no deduplication window and
// ignores the token; there FINAL alone hides the copies.
func (s *Store) Append(ctx context.Context, b facts.Batch) error {
	if err := insert(ctx, s, "customer_events",
		"event_id, event_name, customer_id, status, document_kind, occurred_on, recorded_on",
		b.CustomerEvents, func(e facts.CustomerEvent) []any {
			return []any{u(e.EventID), e.EventName, u(e.CustomerID), e.Status, e.DocumentKind, e.OccurredOn, e.RecordedOn}
		}); err != nil {
		return err
	}
	if err := insert(ctx, s, "wallet_operations",
		"event_id, event_name, operation, wallet_id, customer_id, operation_id, counterparty_wallet_id, "+
			"counterparty_customer_id, amount, currency, reason_code, occurred_on, recorded_on",
		b.WalletOperations, func(e facts.WalletOperation) []any {
			return []any{u(e.EventID), e.EventName, e.Operation, u(e.WalletID), u(e.CustomerID), u(e.OperationID),
				u(e.CounterpartyWalletID), u(e.CounterpartyCustomerID), e.Amount, e.Currency, e.ReasonCode,
				e.OccurredOn, e.RecordedOn}
		}); err != nil {
		return err
	}
	if err := insert(ctx, s, "transfer_requests",
		"event_id, event_name, transfer_id, sender_wallet_id, sender_customer_id, recipient_wallet_id, "+
			"recipient_customer_id, amount, currency, occurred_on, recorded_on",
		b.TransferRequests, func(e facts.TransferRequest) []any {
			return []any{u(e.EventID), e.EventName, u(e.TransferID), u(e.SenderWalletID), u(e.SenderCustomerID),
				u(e.RecipientWalletID), u(e.RecipientCustomerID), e.Amount, e.Currency, e.OccurredOn, e.RecordedOn}
		}); err != nil {
		return err
	}
	if err := insert(ctx, s, "payout_requests",
		"event_id, event_name, withdrawal_id, wallet_id, amount, currency, occurred_on, recorded_on",
		b.PayoutRequests, func(e facts.PayoutRequest) []any {
			return []any{u(e.EventID), e.EventName, u(e.WithdrawalID), u(e.WalletID), e.Amount, e.Currency,
				e.OccurredOn, e.RecordedOn}
		}); err != nil {
		return err
	}
	if err := insert(ctx, s, "payout_results",
		"event_id, event_name, payout_id, withdrawal_id, outcome, attempts, reason_code, occurred_on, recorded_on",
		b.PayoutResults, func(e facts.PayoutResult) []any {
			return []any{u(e.EventID), e.EventName, u(e.PayoutID), u(e.WithdrawalID), e.Outcome, e.Attempts,
				e.ReasonCode, e.OccurredOn, e.RecordedOn}
		}); err != nil {
		return err
	}
	return insert(ctx, s, "screening_results",
		"event_id, event_name, screening_id, subject_kind, subject_id, outcome, reason_code, occurred_on, recorded_on",
		b.ScreeningResults, func(e facts.ScreeningResult) []any {
			return []any{u(e.EventID), e.EventName, u(e.ScreeningID), e.SubjectKind, u(e.SubjectID), e.Outcome,
				e.ReasonCode, e.OccurredOn, e.RecordedOn}
		})
}

func insert[T any](ctx context.Context, s *Store, table, columns string, rows []T, values func(T) []any) error {
	if len(rows) == 0 {
		return nil
	}
	ids := make([]string, len(rows))
	for i, r := range rows {
		ids[i] = fmt.Sprint(values(r)[0]) // every fact's first column is its event id
	}
	ctx = ch.Context(ctx, ch.WithSettings(ch.Settings{
		"insert_deduplication_token": DeduplicationToken(s.facts+"."+table, ids)}))

	batch, err := s.conn.PrepareBatch(ctx, "INSERT INTO "+s.facts+"."+table+" ("+columns+")")
	if err != nil {
		return fmt.Errorf("insert into %s: %w", table, err)
	}
	defer func() { _ = batch.Abort() }()

	for _, r := range rows {
		if err := batch.Append(values(r)...); err != nil {
			return fmt.Errorf("insert into %s: %w", table, err)
		}
	}
	if err := batch.Send(); err != nil {
		return fmt.Errorf("insert into %s: %w", table, err)
	}
	return nil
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

// u converts a validated UUID string (the domain only holds valid ones).
func u(id string) uuid.UUID { return uuid.MustParse(id) }
