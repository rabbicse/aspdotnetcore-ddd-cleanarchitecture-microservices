// Package config reads the sandbox's settings from SANDBOX_* environment variables. Every setting has a default, so
// the sandbox starts with no configuration at all.
package config

import (
	"errors"
	"fmt"
	"strconv"
	"strings"
	"time"
)

// Config is the whole configuration.
type Config struct {
	HTTPAddr     string        // SANDBOX_HTTP_ADDR, default :8080
	SMTPAddr     string        // SANDBOX_SMTP_ADDR, default :1025
	SMTPHostname string        // SANDBOX_SMTP_HOSTNAME, default message-sandbox
	PostgresDSN  string        // SANDBOX_POSTGRES_DSN, empty = in-memory store
	MaxMessages  int           // SANDBOX_MAX_MESSAGES, in-memory cap, default 1000
	SMTPDelay    time.Duration // SANDBOX_SMTP_DELAY, default 0
	FailureRate  float64       // SANDBOX_SMTP_FAILURE_RATE, 0..1, default 0
	CORSOrigins  []string      // SANDBOX_CORS_ORIGINS, default http://localhost:13080
	TLSCertFile  string        // SANDBOX_TLS_CERT_FILE (with the key: STARTTLS is offered)
	TLSKeyFile   string        // SANDBOX_TLS_KEY_FILE
}

// DefaultHTTPAddr is also what the health check probes when SANDBOX_HTTP_ADDR is unset.
const DefaultHTTPAddr = ":8080"

// Load reads the configuration through getenv (os.Getenv in production).
func Load(getenv func(string) string) (Config, error) {
	env := func(name, fallback string) string {
		if v := strings.TrimSpace(getenv(name)); v != "" {
			return v
		}
		return fallback
	}

	cfg := Config{
		HTTPAddr:     env("SANDBOX_HTTP_ADDR", DefaultHTTPAddr),
		SMTPAddr:     env("SANDBOX_SMTP_ADDR", ":1025"),
		SMTPHostname: env("SANDBOX_SMTP_HOSTNAME", "message-sandbox"),
		PostgresDSN:  env("SANDBOX_POSTGRES_DSN", ""),
		CORSOrigins:  list(env("SANDBOX_CORS_ORIGINS", "http://localhost:13080")),
		TLSCertFile:  env("SANDBOX_TLS_CERT_FILE", ""),
		TLSKeyFile:   env("SANDBOX_TLS_KEY_FILE", ""),
	}

	var err error
	if cfg.MaxMessages, err = strconv.Atoi(env("SANDBOX_MAX_MESSAGES", "1000")); err != nil || cfg.MaxMessages <= 0 {
		return Config{}, errors.New("SANDBOX_MAX_MESSAGES must be a positive integer")
	}
	if cfg.SMTPDelay, err = time.ParseDuration(env("SANDBOX_SMTP_DELAY", "0s")); err != nil || cfg.SMTPDelay < 0 {
		return Config{}, errors.New("SANDBOX_SMTP_DELAY must be a duration such as 500ms or 2s")
	}
	if cfg.SMTPDelay > 5*time.Minute {
		return Config{}, errors.New("SANDBOX_SMTP_DELAY must be at most 5m")
	}
	if cfg.FailureRate, err = strconv.ParseFloat(env("SANDBOX_SMTP_FAILURE_RATE", "0"), 64); err != nil ||
		cfg.FailureRate < 0 || cfg.FailureRate > 1 {
		return Config{}, errors.New("SANDBOX_SMTP_FAILURE_RATE must be a number from 0 to 1")
	}
	if (cfg.TLSCertFile == "") != (cfg.TLSKeyFile == "") {
		return Config{}, fmt.Errorf("set both SANDBOX_TLS_CERT_FILE and SANDBOX_TLS_KEY_FILE, or neither")
	}
	return cfg, nil
}

func list(s string) []string {
	var out []string
	for _, part := range strings.Split(s, ",") {
		if p := strings.TrimSpace(part); p != "" {
			out = append(out, p)
		}
	}
	return out
}
