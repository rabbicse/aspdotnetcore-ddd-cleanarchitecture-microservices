//go:build integration

// Package testsupport starts the containers the integration tests need. It runs devops/clickhouse/audit-init.sh,
// the same script compose runs, so the tests exercise the real users and grants.
package testsupport

import (
	"context"
	"io"
	"path/filepath"
	"runtime"
	"testing"

	"github.com/testcontainers/testcontainers-go"
	"github.com/testcontainers/testcontainers-go/exec"
	tcclickhouse "github.com/testcontainers/testcontainers-go/modules/clickhouse"
	tckafka "github.com/testcontainers/testcontainers-go/modules/kafka"

	"github.com/rabbicse/aspdotnetcore-ddd-cleanarchitecture-microservices/microservices/Audit/internal/infrastructure/clickhouse"
)

// Images. ClickHouse matches devops/compose; Kafka uses the module's own image (same wire protocol as compose's apache/kafka).
const (
	ClickHouseImage = "clickhouse/clickhouse-server:25.8"
	KafkaImage      = "confluentinc/confluent-local:7.5.0" // the image the Testcontainers Kafka module is built for
)

// Credentials used by the tests (throwaway containers only).
const (
	adminUser      = "admin"
	adminPassword  = "admin-test-password"
	WriterPassword = "writer-test-password'with\\quote"
	ReaderPassword = "reader-test-password"
	Database       = "audit"
)

// ClickHouse is a started server with the audit database and users.
type ClickHouse struct {
	Addr string
}

// Writer is the consumer's options (audit_writer).
func (c ClickHouse) Writer() clickhouse.Options {
	return clickhouse.Options{Addr: c.Addr, Database: Database, Username: "audit_writer", Password: WriterPassword}
}

// Reader is the API's options (audit_reader).
func (c ClickHouse) Reader() clickhouse.Options {
	return clickhouse.Options{Addr: c.Addr, Database: Database, Username: "audit_reader", Password: ReaderPassword}
}

// StartClickHouse starts ClickHouse and runs the init script inside the container.
func StartClickHouse(t *testing.T) ClickHouse {
	t.Helper()
	ctx := context.Background()

	container, err := tcclickhouse.Run(ctx, ClickHouseImage,
		tcclickhouse.WithUsername(adminUser),
		tcclickhouse.WithPassword(adminPassword),
		testcontainers.WithEnv(map[string]string{"CLICKHOUSE_DEFAULT_ACCESS_MANAGEMENT": "1"}),
	)
	testcontainers.CleanupContainer(t, container)
	if err != nil {
		t.Fatalf("start clickhouse: %v", err)
	}

	if err := container.CopyFileToContainer(ctx, initScript(t), "/audit-init.sh", 0o755); err != nil {
		t.Fatalf("copy init script: %v", err)
	}

	code, out, err := container.Exec(ctx, []string{"/audit-init.sh"}, exec.WithEnv([]string{
		"CLICKHOUSE_HOST=127.0.0.1",
		"CLICKHOUSE_ADMIN_USER=" + adminUser,
		"CLICKHOUSE_ADMIN_PASSWORD=" + adminPassword,
		"AUDIT_CLICKHOUSE_WRITER_PASSWORD=" + WriterPassword,
		"AUDIT_CLICKHOUSE_READER_PASSWORD=" + ReaderPassword,
	}))
	if err != nil || code != 0 {
		output, _ := io.ReadAll(out)
		t.Fatalf("audit-init.sh exited %d: %v\n%s", code, err, output)
	}

	addr, err := container.ConnectionHost(ctx)
	if err != nil {
		t.Fatal(err)
	}
	return ClickHouse{Addr: addr}
}

// StartKafka starts a single-node KRaft broker and returns its bootstrap addresses.
func StartKafka(t *testing.T) []string {
	t.Helper()
	ctx := context.Background()

	container, err := tckafka.Run(ctx, KafkaImage, tckafka.WithClusterID("audit-test"))
	testcontainers.CleanupContainer(t, container)
	if err != nil {
		t.Fatalf("start kafka: %v", err)
	}

	brokers, err := container.Brokers(ctx)
	if err != nil {
		t.Fatal(err)
	}
	return brokers
}

// initScript is the path of devops/clickhouse/audit-init.sh, found relative to this file.
func initScript(t *testing.T) string {
	t.Helper()
	_, file, _, _ := runtime.Caller(0)
	// file: <repo>/microservices/Audit/internal/testsupport/clickhouse.go
	repo := filepath.Join(filepath.Dir(file), "..", "..", "..", "..")
	return filepath.Join(repo, "devops", "clickhouse", "audit-init.sh")
}
