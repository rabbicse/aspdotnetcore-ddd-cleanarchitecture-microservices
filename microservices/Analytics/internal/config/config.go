// Package config reads settings from environment variables. Secrets have no defaults: a missing password stops the
// process at startup instead of connecting with a guess.
package config

import (
	"errors"
	"fmt"
	"os"
	"strconv"
	"strings"
	"time"
)

// ClickHouse locates the two analytics databases.
type ClickHouse struct {
	Addr          string
	Database      string
	DailyDatabase string
	Username      string
	Password      string
	RefreshEvery  time.Duration // recent refresh interval
	RecentDays    int           // days before today the recent refresh rewrites
	RebuildEvery  time.Duration // full rebuild interval
}

// Kafka configures the consumer.
type Kafka struct {
	Brokers         []string
	ClientID        string
	GroupID         string
	Topics          []string
	DeadLetterTopic string
	BatchSize       int
	MaxBackoff      time.Duration
}

// Auth configures token verification on the API.
type Auth struct {
	Enabled   bool
	Authority string // Chabi's base URL as the API reaches it; JWKS = {Authority}/.well-known/jwks.json
	Issuer    string // expected iss; defaults to Authority
	Audiences []string
	ClockSkew time.Duration
}

// Consumer is the analytics-consumer's configuration.
type Consumer struct {
	ClickHouse ClickHouse
	Kafka      Kafka
	// MigrateOnStart creates the ClickHouse schema before consuming (ANALYTICS_MIGRATE_ON_START, default true). Compose
	// turns it off and creates it once, in the one-shot analytics-migrate ("analytics-consumer migrate"), so replicas
	// never race.
	MigrateOnStart bool
	HealthAddr     string
}

// API is the analytics-api's configuration.
type API struct {
	ClickHouse ClickHouse
	HTTPAddr   string
	Auth       Auth
	Onboarding Onboarding
}

// Onboarding configures the verified-without-wallet check (gauges analytics.onboarding.*, alert
// VerifiedCustomersWithoutWallet).
type Onboarding struct {
	Enabled    bool          // ANALYTICS_ONBOARDING_MONITOR (default true)
	Interval   time.Duration // ANALYTICS_ONBOARDING_INTERVAL: how often the facts are checked (default 30s)
	StuckAfter time.Duration // ANALYTICS_ONBOARDING_STUCK_AFTER: verified this long ago with no wallet yet (default 15m)
}

// DefaultTopics are every domain topic of docs/events.md.
const DefaultTopics = "kyc.customers,screening.requests,screening.results,wallet.events,payout.requests,payout.results," +
	"partners.card-charge-requests,partners.card-charge-results,partners.bank-payment-requests,partners.bank-payment-results"

// LoadConsumer reads ANALYTICS_CLICKHOUSE_*, ANALYTICS_KAFKA_*, ANALYTICS_MIGRATE_ON_START and
// ANALYTICS_HEALTH_ADDR.
func LoadConsumer() (Consumer, error) {
	ch, err := loadClickHouse("ANALYTICS_CLICKHOUSE_WRITER_USER", "analytics_writer", "ANALYTICS_CLICKHOUSE_WRITER_PASSWORD")
	if err != nil {
		return Consumer{}, err
	}
	batch, err := intVar("ANALYTICS_KAFKA_BATCH_SIZE", 500)
	if err != nil {
		return Consumer{}, err
	}
	backoff, err := durationVar("ANALYTICS_KAFKA_MAX_BACKOFF", 30*time.Second)
	if err != nil {
		return Consumer{}, err
	}

	migrate, err := boolVar("ANALYTICS_MIGRATE_ON_START", true)
	if err != nil {
		return Consumer{}, err
	}

	return Consumer{
		ClickHouse:     ch,
		MigrateOnStart: migrate,
		Kafka: Kafka{
			Brokers:         list(env("ANALYTICS_KAFKA_BROKERS", "localhost:29092")),
			ClientID:        env("ANALYTICS_KAFKA_CLIENT_ID", "analytics-consumer"),
			GroupID:         env("ANALYTICS_KAFKA_GROUP_ID", "analytics"),
			Topics:          list(env("ANALYTICS_KAFKA_TOPICS", DefaultTopics)),
			DeadLetterTopic: env("ANALYTICS_KAFKA_DEAD_LETTER_TOPIC", "analytics.dlq"),
			BatchSize:       batch,
			MaxBackoff:      backoff,
		},
		HealthAddr: env("ANALYTICS_HEALTH_ADDR", ":8081"),
	}, nil
}

// LoadAPI reads ANALYTICS_CLICKHOUSE_*, ANALYTICS_HTTP_ADDR, ANALYTICS_AUTH_* and ANALYTICS_ONBOARDING_*.
func LoadAPI() (API, error) {
	ch, err := loadClickHouse("ANALYTICS_CLICKHOUSE_READER_USER", "analytics_reader", "ANALYTICS_CLICKHOUSE_READER_PASSWORD")
	if err != nil {
		return API{}, err
	}
	auth, err := loadAuth()
	if err != nil {
		return API{}, err
	}
	onboarding, err := loadOnboarding()
	if err != nil {
		return API{}, err
	}
	return API{ClickHouse: ch, HTTPAddr: env("ANALYTICS_HTTP_ADDR", ":8080"), Auth: auth, Onboarding: onboarding}, nil
}

func loadOnboarding() (Onboarding, error) {
	enabled, err := boolVar("ANALYTICS_ONBOARDING_MONITOR", true)
	if err != nil {
		return Onboarding{}, err
	}
	interval, err := durationVar("ANALYTICS_ONBOARDING_INTERVAL", 30*time.Second)
	if err != nil {
		return Onboarding{}, err
	}
	stuck, err := durationVar("ANALYTICS_ONBOARDING_STUCK_AFTER", 15*time.Minute)
	if err != nil {
		return Onboarding{}, err
	}
	if interval < time.Second || stuck < time.Second {
		return Onboarding{}, errors.New("ANALYTICS_ONBOARDING_INTERVAL and ANALYTICS_ONBOARDING_STUCK_AFTER must be at least 1s")
	}
	return Onboarding{Enabled: enabled, Interval: interval, StuckAfter: stuck}, nil
}

func loadAuth() (Auth, error) {
	enabled, err := boolVar("ANALYTICS_AUTH_ENABLED", false)
	if err != nil || !enabled {
		return Auth{}, err
	}
	skew, err := durationVar("ANALYTICS_AUTH_CLOCK_SKEW", 5*time.Second)
	if err != nil {
		return Auth{}, err
	}
	a := Auth{
		Enabled:   true,
		Authority: strings.TrimRight(env("ANALYTICS_AUTH_AUTHORITY", ""), "/"),
		Audiences: list(env("ANALYTICS_AUTH_AUDIENCES", "")),
		ClockSkew: skew,
	}
	a.Issuer = env("ANALYTICS_AUTH_ISSUER", a.Authority)
	if a.Authority == "" || len(a.Audiences) == 0 {
		return Auth{}, errors.New("ANALYTICS_AUTH_AUTHORITY and ANALYTICS_AUTH_AUDIENCES are required when ANALYTICS_AUTH_ENABLED is true")
	}
	return a, nil
}

func loadClickHouse(userVar, defaultUser, passwordVar string) (ClickHouse, error) {
	password := os.Getenv(passwordVar)
	if password == "" {
		return ClickHouse{}, fmt.Errorf("%s is required", passwordVar)
	}
	refresh, err := durationVar("ANALYTICS_REFRESH_INTERVAL", 30*time.Second)
	if err != nil {
		return ClickHouse{}, err
	}
	if refresh < time.Second {
		return ClickHouse{}, errors.New("ANALYTICS_REFRESH_INTERVAL must be at least 1s")
	}
	recent, err := intVar("ANALYTICS_RECENT_DAYS", 7)
	if err != nil {
		return ClickHouse{}, err
	}
	if recent < 1 {
		return ClickHouse{}, errors.New("ANALYTICS_RECENT_DAYS must be at least 1")
	}
	rebuild, err := durationVar("ANALYTICS_REBUILD_INTERVAL", 24*time.Hour)
	if err != nil {
		return ClickHouse{}, err
	}
	if rebuild < refresh {
		return ClickHouse{}, errors.New("ANALYTICS_REBUILD_INTERVAL must not be shorter than ANALYTICS_REFRESH_INTERVAL")
	}
	return ClickHouse{
		Addr:          env("ANALYTICS_CLICKHOUSE_ADDR", "localhost:19000"),
		Database:      env("ANALYTICS_CLICKHOUSE_DATABASE", "analytics"),
		DailyDatabase: env("ANALYTICS_CLICKHOUSE_DAILY_DATABASE", "analytics_daily"),
		Username:      env(userVar, defaultUser),
		Password:      password,
		RefreshEvery:  refresh,
		RecentDays:    recent,
		RebuildEvery:  rebuild,
	}, nil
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
