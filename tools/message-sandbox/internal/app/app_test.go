package app_test

import (
	"context"
	"errors"
	"testing"
	"time"

	"github.com/rabbicse/aspdotnetcore-ddd-cleanarchitecture-microservices/tools/message-sandbox/internal/app"
	"github.com/rabbicse/aspdotnetcore-ddd-cleanarchitecture-microservices/tools/message-sandbox/internal/domain"
)

var now = time.Date(2026, 12, 16, 9, 30, 0, 0, time.UTC)

type fakeStore struct {
	added      []domain.Message
	lastFilter domain.Filter
	cleared    bool
	err        error
}

func (f *fakeStore) Add(_ context.Context, m domain.Message) error {
	f.added = append(f.added, m)
	return f.err
}

func (f *fakeStore) List(_ context.Context, filter domain.Filter) ([]domain.Message, error) {
	f.lastFilter = filter
	return f.added, f.err
}

func (f *fakeStore) Get(_ context.Context, id string) (domain.Message, error) {
	for _, m := range f.added {
		if m.ID == id {
			return m, nil
		}
	}
	return domain.Message{}, domain.ErrNotFound
}

func (f *fakeStore) Clear(context.Context) error { f.cleared = true; return f.err }
func (f *fakeStore) Ping(context.Context) error  { return f.err }

func newService(store app.Store) *app.Service {
	return app.NewService(store, app.WithClock(func() time.Time { return now }), app.WithIDs(func() string { return "id-1" }))
}

func TestReceiveEmailStoresTheMessage(t *testing.T) {
	store := &fakeStore{}
	m, err := newService(store).ReceiveEmail(context.Background(), app.Email{
		From: "no-reply@wallet.example", To: []string{"customer-1@wallet.example"}, Subject: "Welcome", Text: "hi", HTML: "<p>hi</p>",
	})
	if err != nil {
		t.Fatal(err)
	}
	if m.ID != "id-1" || !m.ReceivedOn.Equal(now) || len(store.added) != 1 || store.added[0].Subject != "Welcome" {
		t.Fatalf("m = %+v, store = %+v", m, store.added)
	}
}

func TestSendSMSRejectsAnInvalidMessageWithoutStoringIt(t *testing.T) {
	store := &fakeStore{}
	if _, err := newService(store).SendSMS(context.Background(), app.SMS{To: "", Text: "x"}); !errors.Is(err, domain.ErrInvalid) {
		t.Fatalf("err = %v", err)
	}
	if len(store.added) != 0 {
		t.Fatal("an invalid SMS was stored")
	}
}

func TestListNormalizesTheFilter(t *testing.T) {
	store := &fakeStore{}
	if _, err := newService(store).List(context.Background(), domain.Filter{To: " a@x.test ", Limit: 0}); err != nil {
		t.Fatal(err)
	}
	if store.lastFilter.To != "a@x.test" || store.lastFilter.Limit != domain.DefaultLimit {
		t.Fatalf("filter = %+v", store.lastFilter)
	}
}

func TestChaosRefusesTheConfiguredShare(t *testing.T) {
	values := []float64{0.1, 0.6, 0.29, 0.9}
	i := 0
	chaos := app.Chaos{FailureRate: 0.3, Rand: func() float64 { v := values[i]; i++; return v }}

	var refused int
	for range values {
		if errors.Is(chaos.Apply(context.Background()), app.ErrChaosRefused) {
			refused++
		}
	}
	if refused != 2 {
		t.Fatalf("refused %d of 4, want 2", refused)
	}
}

func TestChaosZeroValueDoesNothing(t *testing.T) {
	if (app.Chaos{}).Enabled() {
		t.Fatal("zero chaos must be disabled")
	}
	if err := (app.Chaos{}).Apply(context.Background()); err != nil {
		t.Fatal(err)
	}
}

func TestChaosDelayStopsWithTheContext(t *testing.T) {
	ctx, cancel := context.WithCancel(context.Background())
	cancel()
	if err := (app.Chaos{Delay: time.Hour}).Apply(ctx); !errors.Is(err, context.Canceled) {
		t.Fatalf("err = %v", err)
	}
}
