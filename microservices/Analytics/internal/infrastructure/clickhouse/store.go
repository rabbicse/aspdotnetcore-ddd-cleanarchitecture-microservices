// Package clickhouse implements the analytics store (facts) and reader (daily aggregates) on ClickHouse.
package clickhouse

import (
	"context"
	_ "embed"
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
	Addr          string // host:port of the native protocol, e.g. clickhouse:9000
	Database      string // facts, e.g. analytics
	DailyDatabase string // aggregates, e.g. analytics_daily
	Username      string
	Password      string
	// RefreshEvery is how often the refreshable views recompute the aggregates (whole seconds, at least 1).
	RefreshEvery time.Duration
}

// Store is the ClickHouse implementation of application.Store and application.Reader.
type Store struct {
	conn  driver.Conn
	facts string
	daily string
	every int
}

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

	conn, err := ch.Open(&ch.Options{
		Addr: []string{o.Addr},
		Auth: ch.Auth{Database: o.Database, Username: o.Username, Password: o.Password},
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
	return &Store{conn: conn, facts: o.Database, daily: o.DailyDatabase, every: every}, nil
}

// Close closes the connection pool.
func (s *Store) Close() error { return s.conn.Close() }

// Statements returns the migration statements with the database names and refresh interval filled in.
func (s *Store) Statements() []string {
	r := strings.NewReplacer("{facts}", s.facts, "{daily}", s.daily, "{refresh}", strconv.Itoa(s.every))
	return append(split(r.Replace(factsSQL)), split(r.Replace(dailySQL))...)
}

// Migrate creates the fact tables, the aggregate tables and the refreshable views. Only the consumer calls it; the
// API's user cannot create anything. Safe to repeat: tables are created if missing, views are recreated.
func (s *Store) Migrate(ctx context.Context) error {
	for _, stmt := range s.Statements() {
		if err := s.conn.Exec(ctx, stmt); err != nil {
			return fmt.Errorf("migrate: %w\n%s", err, firstLine(stmt))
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

// Ready reports whether ClickHouse answers and the newest aggregate table exists (the consumer has migrated).
func (s *Store) Ready(ctx context.Context) error {
	if err := s.conn.Ping(ctx); err != nil {
		return err
	}
	var exists uint8
	if err := s.conn.QueryRow(ctx, "EXISTS TABLE "+s.daily+".daily_screenings").Scan(&exists); err != nil {
		return err
	}
	if exists != 1 {
		return fmt.Errorf("table %s.daily_screenings does not exist yet", s.daily)
	}
	return nil
}

// Append inserts the batch, one insert per table. A failure part-way is retried as a whole by the caller; the
// tables collapse what was already inserted (ReplacingMergeTree keyed by event id, read with FINAL).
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

// u converts a validated UUID string (the domain only holds valid ones).
func u(id string) uuid.UUID { return uuid.MustParse(id) }
