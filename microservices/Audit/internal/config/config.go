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

// ClickHouse locates the audit database.
type ClickHouse struct {
	Addr     string
	Database string
	Username string
	Password string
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

// Consumer is the audit-consumer's configuration.
type Consumer struct {
	ClickHouse ClickHouse
	Kafka      Kafka
	// MigrateOnStart creates the ClickHouse schema before consuming (AUDIT_MIGRATE_ON_START, default true). Compose
	// turns it off and creates it once, in the one-shot audit-migrate ("audit-consumer migrate"), so replicas
	// never race.
	MigrateOnStart bool
	// HealthAddr serves /health/live and /health/ready for the container's health check.
	HealthAddr string
}

// API is the audit-api's configuration.
type API struct {
	ClickHouse ClickHouse
	HTTPAddr   string
}

// LoadConsumer reads AUDIT_CLICKHOUSE_*, AUDIT_KAFKA_*, AUDIT_MIGRATE_ON_START and AUDIT_HEALTH_ADDR.
func LoadConsumer() (Consumer, error) {
	ch, err := loadClickHouse("AUDIT_CLICKHOUSE_WRITER_USER", "audit_writer", "AUDIT_CLICKHOUSE_WRITER_PASSWORD")
	if err != nil {
		return Consumer{}, err
	}

	batch, err := intVar("AUDIT_KAFKA_BATCH_SIZE", 500)
	if err != nil {
		return Consumer{}, err
	}

	backoff, err := durationVar("AUDIT_KAFKA_MAX_BACKOFF", 30*time.Second)
	if err != nil {
		return Consumer{}, err
	}

	migrate, err := boolVar("AUDIT_MIGRATE_ON_START", true)
	if err != nil {
		return Consumer{}, err
	}

	return Consumer{
		ClickHouse:     ch,
		MigrateOnStart: migrate,
		Kafka: Kafka{
			Brokers:         list(env("AUDIT_KAFKA_BROKERS", "localhost:29092")),
			ClientID:        env("AUDIT_KAFKA_CLIENT_ID", "audit-consumer"),
			GroupID:         env("AUDIT_KAFKA_GROUP_ID", "audit-trail"),
			Topics:          list(env("AUDIT_KAFKA_TOPICS", "kyc.customers")),
			DeadLetterTopic: env("AUDIT_KAFKA_DEAD_LETTER_TOPIC", "audit.dlq"),
			BatchSize:       batch,
			MaxBackoff:      backoff,
		},
		HealthAddr: env("AUDIT_HEALTH_ADDR", ":8081"),
	}, nil
}

// LoadAPI reads AUDIT_CLICKHOUSE_* and AUDIT_HTTP_ADDR.
func LoadAPI() (API, error) {
	ch, err := loadClickHouse("AUDIT_CLICKHOUSE_READER_USER", "audit_reader", "AUDIT_CLICKHOUSE_READER_PASSWORD")
	if err != nil {
		return API{}, err
	}
	return API{ClickHouse: ch, HTTPAddr: env("AUDIT_HTTP_ADDR", ":8080")}, nil
}

func loadClickHouse(userVar, defaultUser, passwordVar string) (ClickHouse, error) {
	password := os.Getenv(passwordVar)
	if password == "" {
		return ClickHouse{}, fmt.Errorf("%s is required", passwordVar)
	}
	return ClickHouse{
		Addr:     env("AUDIT_CLICKHOUSE_ADDR", "localhost:19000"),
		Database: env("AUDIT_CLICKHOUSE_DATABASE", "audit"),
		Username: env(userVar, defaultUser),
		Password: password,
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
