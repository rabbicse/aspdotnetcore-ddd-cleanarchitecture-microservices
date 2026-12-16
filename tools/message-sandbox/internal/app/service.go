package app

import (
	"context"
	"time"

	"github.com/rabbicse/aspdotnetcore-ddd-cleanarchitecture-microservices/tools/message-sandbox/internal/domain"
)

// Email is an email as the SMTP adapter decoded it.
type Email struct {
	From    string
	To      []string
	Subject string
	Text    string
	HTML    string
}

// SMS is a request to the generic SMS endpoint.
type SMS struct {
	From string
	To   string
	Text string
}

// Service runs the use cases.
type Service struct {
	store Store
	now   func() time.Time
	newID func() string
}

// Option changes a Service (tests use them for a fixed clock and ids).
type Option func(*Service)

// WithClock sets the clock.
func WithClock(now func() time.Time) Option { return func(s *Service) { s.now = now } }

// WithIDs sets the id generator.
func WithIDs(newID func() string) Option { return func(s *Service) { s.newID = newID } }

// NewService returns the use cases over store.
func NewService(store Store, opts ...Option) *Service {
	s := &Service{store: store, now: time.Now, newID: domain.NewID}
	for _, o := range opts {
		o(s)
	}
	return s
}

// ReceiveEmail stores an email that arrived over SMTP.
func (s *Service) ReceiveEmail(ctx context.Context, e Email) (domain.Message, error) {
	m, err := domain.NewEmail(s.newID(), e.From, e.To, e.Subject, e.Text, e.HTML, s.now())
	if err != nil {
		return domain.Message{}, err
	}
	return m, s.store.Add(ctx, m)
}

// SendSMS stores an SMS posted to the SMS endpoint, as if a gateway had accepted it.
func (s *Service) SendSMS(ctx context.Context, sms SMS) (domain.Message, error) {
	m, err := domain.NewSMS(s.newID(), sms.From, sms.To, sms.Text, s.now())
	if err != nil {
		return domain.Message{}, err
	}
	return m, s.store.Add(ctx, m)
}

// List returns the matching messages, newest first.
func (s *Service) List(ctx context.Context, f domain.Filter) ([]domain.Message, error) {
	return s.store.List(ctx, f.Normalize())
}

// Get returns one message or domain.ErrNotFound.
func (s *Service) Get(ctx context.Context, id string) (domain.Message, error) {
	return s.store.Get(ctx, id)
}

// Clear deletes every message.
func (s *Service) Clear(ctx context.Context) error { return s.store.Clear(ctx) }

// Ready reports whether the store answers.
func (s *Service) Ready(ctx context.Context) error { return s.store.Ping(ctx) }
