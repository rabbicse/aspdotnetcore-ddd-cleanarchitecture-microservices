package config_test

import (
	"testing"
	"time"

	"github.com/rabbicse/aspdotnetcore-ddd-cleanarchitecture-microservices/microservices/Realtime/internal/config"
)

func TestDefaults(t *testing.T) {
	cfg, err := config.Load()
	if err != nil {
		t.Fatal(err)
	}
	if cfg.HTTPAddr != ":8080" || cfg.Kafka.GroupID != "realtime" || cfg.Kafka.OwnersTopic != "realtime.owners" ||
		cfg.Auth.Enabled || cfg.WebSocket.PingInterval != 25*time.Second || cfg.WebSocket.MaxConnectionsPerOwner != 10 {
		t.Fatalf("defaults = %+v", cfg)
	}
}

func TestAuthNeedsAuthorityAndAudience(t *testing.T) {
	t.Setenv("REALTIME_AUTH_ENABLED", "true")
	if _, err := config.Load(); err == nil {
		t.Fatal("auth on without authority accepted")
	}
	t.Setenv("REALTIME_AUTH_AUTHORITY", "http://chabi:8080/")
	t.Setenv("REALTIME_AUTH_AUDIENCES", "app_1, app_2")
	t.Setenv("REALTIME_ALLOWED_ORIGINS", "localhost:13080, 127.0.0.1:13080")
	cfg, err := config.Load()
	if err != nil {
		t.Fatal(err)
	}
	if cfg.Auth.Issuer != "http://chabi:8080" || len(cfg.Auth.Audiences) != 2 || len(cfg.WebSocket.AllowedOrigins) != 2 {
		t.Fatalf("auth = %+v origins = %v", cfg.Auth, cfg.WebSocket.AllowedOrigins)
	}
	t.Setenv("REALTIME_PING_INTERVAL", "soon")
	if _, err := config.Load(); err == nil {
		t.Fatal("bad duration accepted")
	}
}
