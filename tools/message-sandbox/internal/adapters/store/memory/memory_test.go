package memory_test

import (
	"context"
	"errors"
	"fmt"
	"sync"
	"testing"
	"time"

	"github.com/rabbicse/aspdotnetcore-ddd-cleanarchitecture-microservices/tools/message-sandbox/internal/adapters/store/memory"
	"github.com/rabbicse/aspdotnetcore-ddd-cleanarchitecture-microservices/tools/message-sandbox/internal/domain"
)

var ctx = context.Background()

func email(id, to string, at int) domain.Message {
	m, _ := domain.NewEmail(id, "f@x.test", []string{to}, "s", "t", "", time.Date(2026, 12, 16, 0, 0, at, 0, time.UTC))
	return m
}

func TestListIsNewestFirstAndFiltered(t *testing.T) {
	s := memory.New(10)
	_ = s.Add(ctx, email("1", "a@x.test", 1))
	_ = s.Add(ctx, email("2", "b@x.test", 2))
	_ = s.Add(ctx, email("3", "A@x.test", 3))
	sms, _ := domain.NewSMS("4", "", "a@x.test", "hi", time.Now())
	_ = s.Add(ctx, sms)

	got, _ := s.List(ctx, domain.Filter{To: "a@x.test", Channel: domain.ChannelEmail})
	if len(got) != 2 || got[0].ID != "3" || got[1].ID != "1" {
		t.Fatalf("got %v", ids(got))
	}

	got, _ = s.List(ctx, domain.Filter{Limit: 2})
	if len(got) != 2 || got[0].ID != "4" {
		t.Fatalf("got %v", ids(got))
	}
}

func TestTheOldestMessagesAreEvicted(t *testing.T) {
	s := memory.New(2)
	for i := 1; i <= 3; i++ {
		_ = s.Add(ctx, email(fmt.Sprint(i), "a@x.test", i))
	}
	if _, err := s.Get(ctx, "1"); !errors.Is(err, domain.ErrNotFound) {
		t.Fatalf("message 1 should be evicted, err = %v", err)
	}
	got, _ := s.List(ctx, domain.Filter{})
	if len(got) != 2 {
		t.Fatalf("got %v", ids(got))
	}
}

func TestGetAndClear(t *testing.T) {
	s := memory.New(5)
	_ = s.Add(ctx, email("1", "a@x.test", 1))

	m, err := s.Get(ctx, "1")
	if err != nil || m.ID != "1" {
		t.Fatalf("m = %+v, err = %v", m, err)
	}
	m.To[0] = "changed" // callers get copies
	if again, _ := s.Get(ctx, "1"); again.To[0] != "a@x.test" {
		t.Fatal("the store handed out its own slice")
	}

	_ = s.Clear(ctx)
	if got, _ := s.List(ctx, domain.Filter{}); len(got) != 0 {
		t.Fatalf("after clear: %v", ids(got))
	}
}

func TestConcurrentUse(t *testing.T) {
	s := memory.New(50)
	var wg sync.WaitGroup
	for i := range 20 {
		wg.Go(func() {
			_ = s.Add(ctx, email(fmt.Sprint(i), "a@x.test", i))
			_, _ = s.List(ctx, domain.Filter{})
		})
	}
	wg.Wait()
	if got, _ := s.List(ctx, domain.Filter{Limit: 100}); len(got) != 20 {
		t.Fatalf("got %d messages", len(got))
	}
}

func ids(ms []domain.Message) []string {
	out := make([]string, len(ms))
	for i, m := range ms {
		out[i] = m.ID
	}
	return out
}
