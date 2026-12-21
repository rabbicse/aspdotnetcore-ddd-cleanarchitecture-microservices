package config

import "testing"

func TestLoadConsumerMigratesOnStartByDefault(t *testing.T) {
	t.Setenv("ANALYTICS_CLICKHOUSE_WRITER_PASSWORD", "secret")
	t.Setenv("ANALYTICS_MIGRATE_ON_START", "")

	cfg, err := LoadConsumer()
	if err != nil {
		t.Fatal(err)
	}
	if !cfg.MigrateOnStart {
		t.Fatal("MigrateOnStart = false, want true by default")
	}
}

func TestLoadConsumerLeavesTheSchemaToTheMigrateRun(t *testing.T) {
	t.Setenv("ANALYTICS_CLICKHOUSE_WRITER_PASSWORD", "secret")
	t.Setenv("ANALYTICS_MIGRATE_ON_START", "false")

	cfg, err := LoadConsumer()
	if err != nil {
		t.Fatal(err)
	}
	if cfg.MigrateOnStart {
		t.Fatal("MigrateOnStart = true, want false")
	}
}

func TestLoadConsumerRejectsAnInvalidMigrateOnStart(t *testing.T) {
	t.Setenv("ANALYTICS_CLICKHOUSE_WRITER_PASSWORD", "secret")
	t.Setenv("ANALYTICS_MIGRATE_ON_START", "sometimes")

	if _, err := LoadConsumer(); err == nil {
		t.Fatal("LoadConsumer() error = nil, want an error for ANALYTICS_MIGRATE_ON_START=sometimes")
	}
}
