package smtp_test

import (
	"context"
	"io"
	"log/slog"
	"net"
	netsmtp "net/smtp"
	"strings"
	"sync"
	"testing"
	"time"

	"github.com/emersion/go-sasl"
	gosmtp "github.com/emersion/go-smtp"

	"github.com/rabbicse/aspdotnetcore-ddd-cleanarchitecture-microservices/tools/message-sandbox/internal/adapters/smtp"
	"github.com/rabbicse/aspdotnetcore-ddd-cleanarchitecture-microservices/tools/message-sandbox/internal/app"
	"github.com/rabbicse/aspdotnetcore-ddd-cleanarchitecture-microservices/tools/message-sandbox/internal/domain"
)

type recorder struct {
	mu     sync.Mutex
	emails []app.Email
}

func (r *recorder) ReceiveEmail(_ context.Context, e app.Email) (domain.Message, error) {
	r.mu.Lock()
	defer r.mu.Unlock()
	r.emails = append(r.emails, e)
	return domain.Message{ID: "id", To: e.To}, nil
}

func (r *recorder) all() []app.Email {
	r.mu.Lock()
	defer r.mu.Unlock()
	return append([]app.Email(nil), r.emails...)
}

func start(t *testing.T, chaos app.Chaos) (string, *recorder) {
	t.Helper()
	l, err := net.Listen("tcp", "127.0.0.1:0")
	if err != nil {
		t.Fatal(err)
	}
	rec := &recorder{}
	server := smtp.New(rec, smtp.Options{Hostname: "sandbox.test", Chaos: chaos}, slog.New(slog.NewTextHandler(io.Discard, nil)))
	go func() { _ = server.Serve(l) }()
	t.Cleanup(func() {
		ctx, cancel := context.WithTimeout(context.Background(), 5*time.Second)
		defer cancel()
		_ = server.Shutdown(ctx)
	})
	return l.Addr().String(), rec
}

const body = "From: Wallet <no-reply@wallet.example>\r\nTo: customer-1@wallet.example\r\nSubject: Welcome\r\n" +
	"Content-Type: text/plain; charset=utf-8\r\n\r\nYour wallet is open.\r\n"

func TestSendWithPlainAuth(t *testing.T) {
	addr, rec := start(t, app.Chaos{})

	auth := netsmtp.PlainAuth("", "anyone", "any-password", "127.0.0.1")
	err := netsmtp.SendMail(addr, auth, "no-reply@wallet.example",
		[]string{"customer-1@wallet.example", "customer-2@wallet.example"}, []byte(body))
	if err != nil {
		t.Fatal(err)
	}

	got := rec.all()
	if len(got) != 1 {
		t.Fatalf("received %d emails", len(got))
	}
	e := got[0]
	if e.Subject != "Welcome" || e.From != "Wallet <no-reply@wallet.example>" || len(e.To) != 2 ||
		!strings.Contains(e.Text, "Your wallet is open.") {
		t.Fatalf("email = %+v", e)
	}
}

func TestSendWithLoginAuthAndWithoutAuth(t *testing.T) {
	addr, rec := start(t, app.Chaos{})

	c, err := gosmtp.Dial(addr)
	if err != nil {
		t.Fatal(err)
	}
	defer c.Close()
	if err := c.Auth(sasl.NewLoginClient("user", "secret")); err != nil {
		t.Fatalf("LOGIN: %v", err)
	}
	if err := c.SendMail("a@x.test", []string{"b@x.test"}, strings.NewReader(body)); err != nil {
		t.Fatal(err)
	}

	if err := netsmtp.SendMail(addr, nil, "a@x.test", []string{"c@x.test"}, []byte(body)); err != nil {
		t.Fatalf("no auth: %v", err)
	}
	if n := len(rec.all()); n != 2 {
		t.Fatalf("received %d emails", n)
	}
}

func TestChaosRefusesWithATransientError(t *testing.T) {
	addr, rec := start(t, app.Chaos{FailureRate: 1, Rand: func() float64 { return 0 }})

	err := netsmtp.SendMail(addr, nil, "a@x.test", []string{"b@x.test"}, []byte(body))
	if err == nil || !strings.HasPrefix(err.Error(), "451") {
		t.Fatalf("err = %v, want a 451 reply", err)
	}
	if n := len(rec.all()); n != 0 {
		t.Fatalf("a refused email was stored (%d)", n)
	}
}
