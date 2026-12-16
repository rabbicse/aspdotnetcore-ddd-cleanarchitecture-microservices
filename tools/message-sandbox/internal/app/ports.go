// Package app holds the sandbox's use cases: receive an email, receive an SMS, and read or clear what was received.
// Adapters (SMTP, HTTP, stores) depend on it; it depends only on the domain.
package app

import (
	"context"

	"github.com/rabbicse/aspdotnetcore-ddd-cleanarchitecture-microservices/tools/message-sandbox/internal/domain"
)

// Store keeps received messages. Implementations: in memory (default) and PostgreSQL.
type Store interface {
	// Add stores a message.
	Add(ctx context.Context, m domain.Message) error
	// List returns the messages that match f, newest first, at most f.Limit of them.
	List(ctx context.Context, f domain.Filter) ([]domain.Message, error)
	// Get returns one message or domain.ErrNotFound.
	Get(ctx context.Context, id string) (domain.Message, error)
	// Clear deletes every message.
	Clear(ctx context.Context) error
	// Ping reports whether the store can serve requests.
	Ping(ctx context.Context) error
}
