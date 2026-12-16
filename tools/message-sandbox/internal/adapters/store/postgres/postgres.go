// Package postgres is the optional durable store (SANDBOX_POSTGRES_DSN). It creates its one table at startup.
// Give it a database of its own (for example "sandbox"); it never touches other tables.
package postgres

import (
	"context"
	"errors"
	"fmt"
	"strings"

	"github.com/jackc/pgx/v5"
	"github.com/jackc/pgx/v5/pgxpool"

	"github.com/rabbicse/aspdotnetcore-ddd-cleanarchitecture-microservices/tools/message-sandbox/internal/domain"
)

const schema = `
CREATE TABLE IF NOT EXISTS sandbox_messages (
    seq         bigint GENERATED ALWAYS AS IDENTITY PRIMARY KEY,
    id          text        NOT NULL UNIQUE,
    channel     text        NOT NULL,
    sender      text        NOT NULL,
    recipients  text[]      NOT NULL,
    subject     text        NOT NULL,
    text_body   text        NOT NULL,
    html_body   text        NOT NULL,
    received_on timestamptz NOT NULL
)`

const columns = `id, channel, sender, recipients, subject, text_body, html_body, received_on`

// Store keeps messages in PostgreSQL.
type Store struct {
	pool *pgxpool.Pool
}

// Open connects, checks the connection and creates the table if needed.
func Open(ctx context.Context, dsn string) (*Store, error) {
	pool, err := pgxpool.New(ctx, dsn)
	if err != nil {
		return nil, fmt.Errorf("postgres: %w", err)
	}
	if _, err := pool.Exec(ctx, schema); err != nil {
		pool.Close()
		return nil, fmt.Errorf("postgres: creating table: %w", err)
	}
	return &Store{pool: pool}, nil
}

// Close releases the connections.
func (s *Store) Close() { s.pool.Close() }

// Add stores m.
func (s *Store) Add(ctx context.Context, m domain.Message) error {
	_, err := s.pool.Exec(ctx,
		`INSERT INTO sandbox_messages (`+columns+`) VALUES ($1, $2, $3, $4, $5, $6, $7, $8)`,
		m.ID, string(m.Channel), m.From, m.To, m.Subject, m.Text, m.HTML, m.ReceivedOn)
	return err
}

// List returns the matching messages, newest first.
func (s *Store) List(ctx context.Context, f domain.Filter) ([]domain.Message, error) {
	f = f.Normalize()

	var where []string
	var args []any
	if f.Channel != "" {
		args = append(args, string(f.Channel))
		where = append(where, fmt.Sprintf("channel = $%d", len(args)))
	}
	if f.To != "" {
		args = append(args, f.To)
		where = append(where, fmt.Sprintf("EXISTS (SELECT 1 FROM unnest(recipients) AS r WHERE lower(r) = lower($%d))", len(args)))
	}
	query := `SELECT ` + columns + ` FROM sandbox_messages`
	if len(where) > 0 {
		query += ` WHERE ` + strings.Join(where, " AND ")
	}
	args = append(args, f.Limit)
	query += fmt.Sprintf(` ORDER BY seq DESC LIMIT $%d`, len(args))

	rows, err := s.pool.Query(ctx, query, args...)
	if err != nil {
		return nil, err
	}
	return pgx.CollectRows(rows, scan)
}

// Get returns one message or domain.ErrNotFound.
func (s *Store) Get(ctx context.Context, id string) (domain.Message, error) {
	rows, err := s.pool.Query(ctx, `SELECT `+columns+` FROM sandbox_messages WHERE id = $1`, id)
	if err != nil {
		return domain.Message{}, err
	}
	m, err := pgx.CollectExactlyOneRow(rows, scan)
	if errors.Is(err, pgx.ErrNoRows) {
		return domain.Message{}, domain.ErrNotFound
	}
	return m, err
}

// Clear deletes every message.
func (s *Store) Clear(ctx context.Context) error {
	_, err := s.pool.Exec(ctx, `DELETE FROM sandbox_messages`)
	return err
}

// Ping checks the connection.
func (s *Store) Ping(ctx context.Context) error { return s.pool.Ping(ctx) }

func scan(row pgx.CollectableRow) (domain.Message, error) {
	var m domain.Message
	var channel string
	err := row.Scan(&m.ID, &channel, &m.From, &m.To, &m.Subject, &m.Text, &m.HTML, &m.ReceivedOn)
	m.Channel = domain.Channel(channel)
	m.ReceivedOn = m.ReceivedOn.UTC()
	return m, err
}
