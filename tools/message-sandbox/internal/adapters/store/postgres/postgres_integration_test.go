//go:build integration

package postgres_test

import (
	"context"
	"errors"
	"testing"
	"time"

	"github.com/testcontainers/testcontainers-go"
	tcpostgres "github.com/testcontainers/testcontainers-go/modules/postgres"

	"github.com/rabbicse/aspdotnetcore-ddd-cleanarchitecture-microservices/tools/message-sandbox/internal/adapters/store/postgres"
	"github.com/rabbicse/aspdotnetcore-ddd-cleanarchitecture-microservices/tools/message-sandbox/internal/domain"
)

const image = "postgres:18-alpine"

func open(t *testing.T) *postgres.Store {
	t.Helper()
	ctx := context.Background()

	container, err := tcpostgres.Run(ctx, image,
		tcpostgres.WithDatabase("sandbox"),
		tcpostgres.WithUsername("sandbox"),
		tcpostgres.WithPassword("sandbox-test-password"),
		tcpostgres.BasicWaitStrategies(),
	)
	testcontainers.CleanupContainer(t, container)
	if err != nil {
		t.Fatal(err)
	}
	dsn, err := container.ConnectionString(ctx, "sslmode=disable")
	if err != nil {
		t.Fatal(err)
	}

	store, err := postgres.Open(ctx, dsn)
	if err != nil {
		t.Fatal(err)
	}
	t.Cleanup(store.Close)

	// Opening twice must be harmless (the table already exists).
	again, err := postgres.Open(ctx, dsn)
	if err != nil {
		t.Fatal(err)
	}
	again.Close()
	return store
}

func TestPostgresStore(t *testing.T) {
	ctx := context.Background()
	store := open(t)
	at := time.Date(2026, 12, 16, 9, 30, 0, 0, time.UTC)

	first, _ := domain.NewEmail("e1", "no-reply@wallet.example", []string{"Customer-1@wallet.example", "cc@x.test"}, "Welcome", "hi", "<p>hi</p>", at)
	second, _ := domain.NewEmail("e2", "no-reply@wallet.example", []string{"customer-2@wallet.example"}, "Top-up", "t", "", at.Add(time.Second))
	sms, _ := domain.NewSMS("s1", "Wallet", "customer-1@wallet.example", "code 1234", at.Add(2*time.Second))
	for _, m := range []domain.Message{first, second, sms} {
		if err := store.Add(ctx, m); err != nil {
			t.Fatal(err)
		}
	}

	if err := store.Ping(ctx); err != nil {
		t.Fatal(err)
	}

	all, err := store.List(ctx, domain.Filter{})
	if err != nil || len(all) != 3 || all[0].ID != "s1" || all[2].ID != "e1" {
		t.Fatalf("all = %+v, err = %v", all, err)
	}

	mine, _ := store.List(ctx, domain.Filter{To: "customer-1@WALLET.example", Channel: domain.ChannelEmail})
	if len(mine) != 1 || mine[0].ID != "e1" {
		t.Fatalf("filtered = %+v", mine)
	}

	limited, _ := store.List(ctx, domain.Filter{Limit: 1})
	if len(limited) != 1 || limited[0].ID != "s1" {
		t.Fatalf("limited = %+v", limited)
	}

	got, err := store.Get(ctx, "e1")
	if err != nil || got.Subject != "Welcome" || got.HTML != "<p>hi</p>" || len(got.To) != 2 || !got.ReceivedOn.Equal(at) {
		t.Fatalf("got = %+v, err = %v", got, err)
	}

	if _, err := store.Get(ctx, "missing"); !errors.Is(err, domain.ErrNotFound) {
		t.Fatalf("err = %v", err)
	}

	if err := store.Clear(ctx); err != nil {
		t.Fatal(err)
	}
	if all, _ := store.List(ctx, domain.Filter{}); len(all) != 0 {
		t.Fatalf("after clear: %+v", all)
	}
}
