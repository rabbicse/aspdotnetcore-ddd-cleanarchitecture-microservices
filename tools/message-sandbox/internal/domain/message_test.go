package domain_test

import (
	"errors"
	"strings"
	"testing"
	"time"

	"github.com/rabbicse/aspdotnetcore-ddd-cleanarchitecture-microservices/tools/message-sandbox/internal/domain"
)

var now = time.Date(2026, 12, 16, 9, 30, 0, 0, time.FixedZone("BDT", 6*3600))

func TestNewEmailTrimsRecipientsAndStoresUTC(t *testing.T) {
	m, err := domain.NewEmail("id-1", " Wallet <no-reply@wallet.example> ", []string{" a@x.test ", "", "b@x.test"}, "Hi", "text", "<p>html</p>", now)
	if err != nil {
		t.Fatal(err)
	}
	if m.Channel != domain.ChannelEmail || len(m.To) != 2 || m.To[0] != "a@x.test" {
		t.Fatalf("unexpected message %+v", m)
	}
	if m.ReceivedOn.Location() != time.UTC || !m.ReceivedOn.Equal(now) {
		t.Fatalf("received on = %v", m.ReceivedOn)
	}
}

func TestNewEmailNeedsARecipient(t *testing.T) {
	_, err := domain.NewEmail("id", "from@x.test", []string{" "}, "", "", "", now)
	if !errors.Is(err, domain.ErrInvalid) {
		t.Fatalf("err = %v, want ErrInvalid", err)
	}
}

func TestNewSMSValidates(t *testing.T) {
	cases := map[string]struct{ to, text string }{
		"no recipient": {"", "hello"},
		"no text":      {"+8801700000000", "  "},
		"too long":     {"+8801700000000", strings.Repeat("a", domain.MaxSMSTextLength+1)},
	}
	for name, c := range cases {
		t.Run(name, func(t *testing.T) {
			if _, err := domain.NewSMS("id", "", c.to, c.text, now); !errors.Is(err, domain.ErrInvalid) {
				t.Fatalf("err = %v, want ErrInvalid", err)
			}
		})
	}

	m, err := domain.NewSMS("id", "Wallet", "+8801700000000", "Your code is 1234", now)
	if err != nil || m.Channel != domain.ChannelSMS || m.To[0] != "+8801700000000" {
		t.Fatalf("m = %+v, err = %v", m, err)
	}
}

func TestFilterMatchesRecipientCaseInsensitivelyAndChannel(t *testing.T) {
	m, _ := domain.NewEmail("id", "f@x.test", []string{"Customer-1@Wallet.Example"}, "", "t", "", now)

	if !(domain.Filter{To: "customer-1@wallet.example"}).Matches(m) {
		t.Fatal("expected a case-insensitive recipient match")
	}
	if (domain.Filter{To: "customer-2@wallet.example"}).Matches(m) {
		t.Fatal("another recipient must not match")
	}
	if (domain.Filter{Channel: domain.ChannelSMS}).Matches(m) {
		t.Fatal("an email must not match the sms channel")
	}
}

func TestFilterNormalizeClampsTheLimit(t *testing.T) {
	if got := (domain.Filter{}).Normalize().Limit; got != domain.DefaultLimit {
		t.Fatalf("default limit = %d", got)
	}
	if got := (domain.Filter{Limit: 10_000}).Normalize().Limit; got != domain.MaxLimit {
		t.Fatalf("max limit = %d", got)
	}
}

func TestParseChannel(t *testing.T) {
	for in, want := range map[string]domain.Channel{"": "", "EMAIL": domain.ChannelEmail, " sms ": domain.ChannelSMS} {
		got, err := domain.ParseChannel(in)
		if err != nil || got != want {
			t.Fatalf("ParseChannel(%q) = %q, %v", in, got, err)
		}
	}
	if _, err := domain.ParseChannel("fax"); !errors.Is(err, domain.ErrInvalid) {
		t.Fatalf("err = %v", err)
	}
}

func TestNewIDIsUnique(t *testing.T) {
	a, b := domain.NewID(), domain.NewID()
	if len(a) != 32 || a == b {
		t.Fatalf("ids %q %q", a, b)
	}
}
