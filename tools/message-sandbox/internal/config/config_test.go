package config_test

import (
	"testing"
	"time"

	"github.com/rabbicse/aspdotnetcore-ddd-cleanarchitecture-microservices/tools/message-sandbox/internal/config"
)

func from(vars map[string]string) func(string) string {
	return func(name string) string { return vars[name] }
}

func TestDefaults(t *testing.T) {
	cfg, err := config.Load(from(nil))
	if err != nil {
		t.Fatal(err)
	}
	if cfg.HTTPAddr != ":8080" || cfg.SMTPAddr != ":1025" || cfg.SMTPHostname != "message-sandbox" ||
		cfg.PostgresDSN != "" || cfg.MaxMessages != 1000 || cfg.SMTPDelay != 0 || cfg.FailureRate != 0 ||
		len(cfg.CORSOrigins) != 1 || cfg.CORSOrigins[0] != "http://localhost:13000" {
		t.Fatalf("defaults = %+v", cfg)
	}
}

func TestOverrides(t *testing.T) {
	cfg, err := config.Load(from(map[string]string{
		"SANDBOX_HTTP_ADDR":         ":9000",
		"SANDBOX_MAX_MESSAGES":      "10",
		"SANDBOX_SMTP_DELAY":        "750ms",
		"SANDBOX_SMTP_FAILURE_RATE": "0.5",
		"SANDBOX_CORS_ORIGINS":      "http://a.test, http://b.test",
	}))
	if err != nil {
		t.Fatal(err)
	}
	if cfg.HTTPAddr != ":9000" || cfg.MaxMessages != 10 || cfg.SMTPDelay != 750*time.Millisecond ||
		cfg.FailureRate != 0.5 || len(cfg.CORSOrigins) != 2 || cfg.CORSOrigins[1] != "http://b.test" {
		t.Fatalf("cfg = %+v", cfg)
	}
}

func TestInvalidValues(t *testing.T) {
	for name, vars := range map[string]map[string]string{
		"max messages": {"SANDBOX_MAX_MESSAGES": "0"},
		"delay":        {"SANDBOX_SMTP_DELAY": "soon"},
		"long delay":   {"SANDBOX_SMTP_DELAY": "1h"},
		"rate":         {"SANDBOX_SMTP_FAILURE_RATE": "1.5"},
		"tls half":     {"SANDBOX_TLS_CERT_FILE": "/cert.pem"},
	} {
		t.Run(name, func(t *testing.T) {
			if _, err := config.Load(from(vars)); err == nil {
				t.Fatal("expected an error")
			}
		})
	}
}
