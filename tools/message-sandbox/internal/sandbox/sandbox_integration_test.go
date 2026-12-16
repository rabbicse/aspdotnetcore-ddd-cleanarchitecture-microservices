//go:build integration

package sandbox_test

import (
	"context"
	"encoding/json"
	"io"
	"log/slog"
	"net"
	"net/http"
	netsmtp "net/smtp"
	"net/url"
	"strings"
	"testing"
	"time"

	"github.com/testcontainers/testcontainers-go"
	tcpostgres "github.com/testcontainers/testcontainers-go/modules/postgres"

	sandboxhttp "github.com/rabbicse/aspdotnetcore-ddd-cleanarchitecture-microservices/tools/message-sandbox/internal/adapters/http"
	"github.com/rabbicse/aspdotnetcore-ddd-cleanarchitecture-microservices/tools/message-sandbox/internal/config"
	"github.com/rabbicse/aspdotnetcore-ddd-cleanarchitecture-microservices/tools/message-sandbox/internal/sandbox"
)

// A message as MailKit sends it: multipart/alternative, a quoted-printable text part and a base64 HTML part.
const mailKitStyle = "From: Wallet <no-reply@wallet.example>\r\n" +
	"To: customer-6b1d2c8e-0f4a-4c3e-9a51-2f7d1e0b9c44@wallet.example\r\n" +
	"Subject: =?utf-8?Q?Your_wallet_was_topped_up_=E2=9C=93?=\r\n" +
	"MIME-Version: 1.0\r\n" +
	"Content-Type: multipart/alternative; boundary=\"=-abc\"\r\n\r\n" +
	"--=-abc\r\nContent-Type: text/plain; charset=utf-8\r\nContent-Transfer-Encoding: quoted-printable\r\n\r\n" +
	"You topped up BDT 1,250.00.=0D=0ABalance: BDT 2,000.00\r\n" +
	"--=-abc\r\nContent-Type: text/html; charset=utf-8\r\nContent-Transfer-Encoding: base64\r\n\r\n" +
	"PHA+WW91IHRvcHBlZCB1cCA8Yj5CRFQgMSwyNTAuMDA8L2I+LjwvcD4=\r\n" +
	"--=-abc--\r\n"

const recipient = "customer-6b1d2c8e-0f4a-4c3e-9a51-2f7d1e0b9c44@wallet.example"

type running struct {
	httpURL  string
	smtpAddr string
}

func start(t *testing.T, cfg config.Config) running {
	t.Helper()
	httpL, err := net.Listen("tcp", "127.0.0.1:0")
	if err != nil {
		t.Fatal(err)
	}
	smtpL, err := net.Listen("tcp", "127.0.0.1:0")
	if err != nil {
		t.Fatal(err)
	}

	ctx, cancel := context.WithCancel(context.Background())
	done := make(chan error, 1)
	go func() { done <- sandbox.Run(ctx, cfg, slog.New(slog.NewTextHandler(io.Discard, nil)), httpL, smtpL) }()
	t.Cleanup(func() {
		cancel()
		select {
		case err := <-done:
			if err != nil {
				t.Errorf("Run returned %v", err)
			}
		case <-time.After(20 * time.Second):
			t.Error("Run did not stop")
		}
	})

	r := running{httpURL: "http://" + httpL.Addr().String(), smtpAddr: smtpL.Addr().String()}
	deadline := time.Now().Add(60 * time.Second)
	for {
		resp, err := http.Get(r.httpURL + "/healthz")
		if err == nil {
			_ = resp.Body.Close()
			if resp.StatusCode == http.StatusOK {
				return r
			}
		}
		if time.Now().After(deadline) {
			t.Fatalf("sandbox not healthy: %v", err)
		}
		time.Sleep(100 * time.Millisecond)
	}
}

func defaults(t *testing.T) config.Config {
	t.Helper()
	cfg, err := config.Load(func(string) string { return "" })
	if err != nil {
		t.Fatal(err)
	}
	return cfg
}

func list(t *testing.T, r running, query string) []sandboxhttp.MessageResponse {
	t.Helper()
	resp, err := http.Get(r.httpURL + "/api/messages?" + query)
	if err != nil {
		t.Fatal(err)
	}
	defer resp.Body.Close()
	var body sandboxhttp.ListResponse
	if err := json.NewDecoder(resp.Body).Decode(&body); err != nil {
		t.Fatal(err)
	}
	return body.Items
}

func exercise(t *testing.T, r running) {
	auth := netsmtp.PlainAuth("", "notification", "anything", "127.0.0.1")
	if err := netsmtp.SendMail(r.smtpAddr, auth, "no-reply@wallet.example", []string{recipient}, []byte(mailKitStyle)); err != nil {
		t.Fatal(err)
	}
	resp, err := http.Post(r.httpURL+"/sms/send", "application/json", strings.NewReader(`{"to":"+8801700000000","text":"Your code is 1234"}`))
	if err != nil {
		t.Fatal(err)
	}
	_ = resp.Body.Close()
	if resp.StatusCode != http.StatusCreated {
		t.Fatalf("sms: status %d", resp.StatusCode)
	}

	mine := list(t, r, "to="+url.QueryEscape(strings.ToUpper(recipient)))
	if len(mine) != 1 {
		t.Fatalf("messages for the customer: %d", len(mine))
	}
	m := mine[0]
	if m.Channel != "email" || m.Subject != "Your wallet was topped up ✓" || !strings.Contains(m.Text, "BDT 1,250.00") ||
		m.HTML != "<p>You topped up <b>BDT 1,250.00</b>.</p>" || m.From != "Wallet <no-reply@wallet.example>" {
		t.Fatalf("email = %+v", m)
	}

	if all := list(t, r, ""); len(all) != 2 || all[0].Channel != "sms" {
		t.Fatalf("all = %+v", all)
	}

	page, err := http.Get(r.httpURL + "/messages/" + m.ID)
	if err != nil {
		t.Fatal(err)
	}
	_ = page.Body.Close()
	if page.StatusCode != http.StatusOK {
		t.Fatalf("message page: %d", page.StatusCode)
	}

	req, _ := http.NewRequest(http.MethodDelete, r.httpURL+"/api/messages", nil)
	del, err := http.DefaultClient.Do(req)
	if err != nil {
		t.Fatal(err)
	}
	_ = del.Body.Close()
	if left := list(t, r, ""); del.StatusCode != http.StatusNoContent || len(left) != 0 {
		t.Fatalf("delete: %d, left %d", del.StatusCode, len(left))
	}
}

func TestEndToEndInMemory(t *testing.T) {
	exercise(t, start(t, defaults(t)))
}

func TestEndToEndOnPostgres(t *testing.T) {
	ctx := context.Background()
	container, err := tcpostgres.Run(ctx, "postgres:18-alpine",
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

	cfg := defaults(t)
	cfg.PostgresDSN = dsn
	exercise(t, start(t, cfg))
}

func TestChaosMakesTheSenderRetry(t *testing.T) {
	cfg := defaults(t)
	cfg.FailureRate = 1
	cfg.SMTPDelay = 50 * time.Millisecond
	r := start(t, cfg)

	err := netsmtp.SendMail(r.smtpAddr, nil, "no-reply@wallet.example", []string{recipient}, []byte(mailKitStyle))
	if err == nil || !strings.HasPrefix(err.Error(), "451") {
		t.Fatalf("err = %v, want 451", err)
	}
	if got := list(t, r, ""); len(got) != 0 {
		t.Fatalf("a refused message was stored: %+v", got)
	}
}
