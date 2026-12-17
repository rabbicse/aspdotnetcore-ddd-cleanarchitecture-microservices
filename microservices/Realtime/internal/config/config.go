// Package config reads Realtime's settings from REALTIME_* environment variables.
package config

import (
	"errors"
	"os"
	"strconv"
	"strings"
	"time"
)

// Kafka configures the three readers (see the README, "How it works").
type Kafka struct {
	Brokers        []string
	ClientID       string
	GroupID        string // the owner indexer's consumer group
	CustomersTopic string // kyc.customers
	WalletTopic    string // wallet.events
	OwnersTopic    string // realtime.owners, compacted: customerId -> ownerId
}

// Auth configures token verification on /ws.
type Auth struct {
	Enabled   bool
	Authority string // Chabi's base URL as Realtime reaches it; JWKS = {Authority}/.well-known/jwks.json
	Issuer    string // expected iss; defaults to Authority
	Audiences []string
	ClockSkew time.Duration
}

// WebSocket configures connections.
type WebSocket struct {
	AllowedOrigins         []string // host patterns (path.Match) besides the request's own host, e.g. localhost:13080
	MaxConnections         int
	MaxConnectionsPerOwner int
	SendBuffer             int
	PingInterval           time.Duration
	WriteTimeout           time.Duration
}

// Config is the whole configuration.
type Config struct {
	HTTPAddr  string
	Kafka     Kafka
	Auth      Auth
	WebSocket WebSocket
}

// Load reads the environment.
func Load() (Config, error) {
	auth, err := loadAuth()
	if err != nil {
		return Config{}, err
	}
	maxConns, err := intVar("REALTIME_MAX_CONNECTIONS", 10000)
	if err != nil {
		return Config{}, err
	}
	perOwner, err := intVar("REALTIME_MAX_CONNECTIONS_PER_USER", 10)
	if err != nil {
		return Config{}, err
	}
	buffer, err := intVar("REALTIME_SEND_BUFFER", 32)
	if err != nil {
		return Config{}, err
	}
	ping, err := durationVar("REALTIME_PING_INTERVAL", 25*time.Second)
	if err != nil {
		return Config{}, err
	}
	write, err := durationVar("REALTIME_WRITE_TIMEOUT", 10*time.Second)
	if err != nil {
		return Config{}, err
	}

	return Config{
		HTTPAddr: env("REALTIME_HTTP_ADDR", ":8080"),
		Kafka: Kafka{
			Brokers:        list(env("REALTIME_KAFKA_BROKERS", "localhost:29092")),
			ClientID:       env("REALTIME_KAFKA_CLIENT_ID", "realtime"),
			GroupID:        env("REALTIME_KAFKA_GROUP_ID", "realtime"),
			CustomersTopic: env("REALTIME_KAFKA_CUSTOMERS_TOPIC", "kyc.customers"),
			WalletTopic:    env("REALTIME_KAFKA_WALLET_TOPIC", "wallet.events"),
			OwnersTopic:    env("REALTIME_KAFKA_OWNERS_TOPIC", "realtime.owners"),
		},
		Auth: auth,
		WebSocket: WebSocket{
			AllowedOrigins:         list(env("REALTIME_ALLOWED_ORIGINS", "")),
			MaxConnections:         maxConns,
			MaxConnectionsPerOwner: perOwner,
			SendBuffer:             buffer,
			PingInterval:           ping,
			WriteTimeout:           write,
		},
	}, nil
}

func loadAuth() (Auth, error) {
	enabled, err := boolVar("REALTIME_AUTH_ENABLED", false)
	if err != nil || !enabled {
		return Auth{}, err
	}
	skew, err := durationVar("REALTIME_AUTH_CLOCK_SKEW", 5*time.Second)
	if err != nil {
		return Auth{}, err
	}
	a := Auth{
		Enabled:   true,
		Authority: strings.TrimRight(env("REALTIME_AUTH_AUTHORITY", ""), "/"),
		Audiences: list(env("REALTIME_AUTH_AUDIENCES", "")),
		ClockSkew: skew,
	}
	a.Issuer = env("REALTIME_AUTH_ISSUER", a.Authority)
	if a.Authority == "" || len(a.Audiences) == 0 {
		return Auth{}, errors.New("REALTIME_AUTH_AUTHORITY and REALTIME_AUTH_AUDIENCES are required when REALTIME_AUTH_ENABLED is true")
	}
	return a, nil
}

func env(name, fallback string) string {
	if v := strings.TrimSpace(os.Getenv(name)); v != "" {
		return v
	}
	return fallback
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

func intVar(name string, fallback int) (int, error) {
	v := os.Getenv(name)
	if v == "" {
		return fallback, nil
	}
	n, err := strconv.Atoi(v)
	if err != nil || n <= 0 {
		return 0, errors.New(name + " must be a positive integer")
	}
	return n, nil
}

func boolVar(name string, fallback bool) (bool, error) {
	v := strings.TrimSpace(os.Getenv(name))
	if v == "" {
		return fallback, nil
	}
	b, err := strconv.ParseBool(v)
	if err != nil {
		return false, errors.New(name + " must be true or false")
	}
	return b, nil
}

func durationVar(name string, fallback time.Duration) (time.Duration, error) {
	v := os.Getenv(name)
	if v == "" {
		return fallback, nil
	}
	d, err := time.ParseDuration(v)
	if err != nil || d <= 0 {
		return 0, errors.New(name + " must be a positive duration such as 30s")
	}
	return d, nil
}
