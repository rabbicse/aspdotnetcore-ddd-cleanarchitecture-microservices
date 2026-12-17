// Package memory is the default store: messages live in the process and are lost on restart. The oldest messages are
// evicted once the store holds its maximum.
package memory

import (
	"context"
	"slices"
	"sync"

	"github.com/rabbicse/aspdotnetcore-ddd-cleanarchitecture-microservices/tools/message-sandbox/internal/domain"
)

// Store is a bounded, concurrency-safe in-memory store.
type Store struct {
	mu       sync.RWMutex
	messages []domain.Message // oldest first
	max      int
}

// New returns a store that keeps at most maxMessages (at least 1).
func New(maxMessages int) *Store {
	return &Store{max: max(maxMessages, 1)}
}

// Add appends m and evicts the oldest messages beyond the maximum.
func (s *Store) Add(_ context.Context, m domain.Message) error {
	s.mu.Lock()
	defer s.mu.Unlock()
	s.messages = append(s.messages, clone(m))
	if over := len(s.messages) - s.max; over > 0 {
		s.messages = slices.Delete(s.messages, 0, over)
	}
	return nil
}

// List returns the matching messages, newest first.
func (s *Store) List(_ context.Context, f domain.Filter) ([]domain.Message, error) {
	f = f.Normalize()
	s.mu.RLock()
	defer s.mu.RUnlock()

	out := make([]domain.Message, 0, min(f.Limit, len(s.messages)))
	for i := len(s.messages) - 1; i >= 0 && len(out) < f.Limit; i-- {
		if f.Matches(s.messages[i]) {
			out = append(out, clone(s.messages[i]))
		}
	}
	return out, nil
}

// Get returns one message or domain.ErrNotFound.
func (s *Store) Get(_ context.Context, id string) (domain.Message, error) {
	s.mu.RLock()
	defer s.mu.RUnlock()
	for _, m := range s.messages {
		if m.ID == id {
			return clone(m), nil
		}
	}
	return domain.Message{}, domain.ErrNotFound
}

// Clear deletes every message.
func (s *Store) Clear(context.Context) error {
	s.mu.Lock()
	defer s.mu.Unlock()
	s.messages = nil
	return nil
}

// Ping always succeeds.
func (s *Store) Ping(context.Context) error { return nil }

func clone(m domain.Message) domain.Message {
	m.To = slices.Clone(m.To)
	return m
}
