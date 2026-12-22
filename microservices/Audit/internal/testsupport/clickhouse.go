//go:build integration

// Package testsupport starts the containers the integration tests need. It runs devops/clickhouse/audit-init.sh,
// the same script compose runs, so the tests exercise the real users and grants.
package testsupport

import (
	"context"
	"io"
	"path/filepath"
	"runtime"
	"strconv"
	"strings"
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

// replicaConfig turns one server into a replica of a one-replica shard: an embedded single-node Keeper, the macros
// the Replicated engines need, and the ha overlay's profile (devops/clickhouse/ha/profile.xml).
const replicaConfig = `<clickhouse>
    <keeper_server>
        <tcp_port>9181</tcp_port>
        <server_id>1</server_id>
        <log_storage_path>/var/lib/clickhouse/coordination/log</log_storage_path>
        <snapshot_storage_path>/var/lib/clickhouse/coordination/snapshots</snapshot_storage_path>
        <raft_configuration><server><id>1</id><hostname>localhost</hostname><port>9234</port></server></raft_configuration>
    </keeper_server>
    <zookeeper><node><host>localhost</host><port>9181</port></node></zookeeper>
    <macros><shard>01</shard><replica>test</replica></macros>
</clickhouse>`

// StartClickHouse starts ClickHouse and runs the init script inside the container, as without the ha overlay.
func StartClickHouse(t *testing.T) ClickHouse {
	t.Helper()
	return startClickHouse(t, false)
}

// StartReplicatedClickHouse starts ClickHouse as a replica (embedded Keeper) and runs the init script with
// CLICKHOUSE_REPLICATED=true, as the ha overlay does: the databases are Replicated.
func StartReplicatedClickHouse(t *testing.T) ClickHouse {
	t.Helper()
	return startClickHouse(t, true)
}

func startClickHouse(t *testing.T, replicated bool) ClickHouse {
	t.Helper()
	ctx := context.Background()

	opts := []testcontainers.ContainerCustomizer{
		tcclickhouse.WithUsername(adminUser),
		tcclickhouse.WithPassword(adminPassword),
		testcontainers.WithEnv(map[string]string{"CLICKHOUSE_DEFAULT_ACCESS_MANAGEMENT": "1"}),
	}
	if replicated {
		opts = append(opts, testcontainers.WithFiles(
			testcontainers.ContainerFile{Reader: strings.NewReader(replicaConfig),
				ContainerFilePath: "/etc/clickhouse-server/config.d/replica.xml", FileMode: 0o644},
			testcontainers.ContainerFile{HostFilePath: haProfile(t),
				ContainerFilePath: "/etc/clickhouse-server/users.d/replication.xml", FileMode: 0o644},
		))
	}
	container, err := tcclickhouse.Run(ctx, ClickHouseImage, opts...)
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
		"CLICKHOUSE_REPLICATED=" + strconv.FormatBool(replicated),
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

// haProfile is the path of devops/clickhouse/ha/profile.xml.
func haProfile(t *testing.T) string {
	t.Helper()
	return filepath.Join(filepath.Dir(initScript(t)), "ha", "profile.xml")
}
