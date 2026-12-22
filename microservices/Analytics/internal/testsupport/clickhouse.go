//go:build integration

// Package testsupport starts the containers the integration tests need. It runs devops/clickhouse/analytics-init.sh,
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
	"time"

	ch "github.com/ClickHouse/clickhouse-go/v2"
	"github.com/testcontainers/testcontainers-go"
	"github.com/testcontainers/testcontainers-go/exec"
	tcclickhouse "github.com/testcontainers/testcontainers-go/modules/clickhouse"
	tckafka "github.com/testcontainers/testcontainers-go/modules/kafka"

	"github.com/rabbicse/aspdotnetcore-ddd-cleanarchitecture-microservices/microservices/Analytics/internal/infrastructure/clickhouse"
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
	Database       = "analytics"
	DailyDatabase  = "analytics_daily"
)

// RecentDays is the recent window the tests use (the default is 7).
const RecentDays = 2

// ClickHouse is a started server with the analytics databases and users.
type ClickHouse struct {
	Addr string
}

func (c ClickHouse) options(user, password string) clickhouse.Options {
	return clickhouse.Options{Addr: c.Addr, Database: Database, DailyDatabase: DailyDatabase, Username: user,
		Password: password, RefreshEvery: time.Hour, RecentDays: RecentDays, RebuildEvery: 24 * time.Hour}
	// tests refresh on demand (Refresh, RefreshRecent, RefreshFull)
}

// Writer is the consumer's options (analytics_writer).
func (c ClickHouse) Writer() clickhouse.Options { return c.options("analytics_writer", WriterPassword) }

// Reader is the API's options (analytics_reader).
func (c ClickHouse) Reader() clickhouse.Options { return c.options("analytics_reader", ReaderPassword) }

// Conn opens a raw connection as the given user ("admin", "analytics_writer" or "analytics_reader").
func (c ClickHouse) Conn(t *testing.T, user string) ch.Conn {
	t.Helper()
	password := map[string]string{"admin": adminPassword, "analytics_writer": WriterPassword,
		"analytics_reader": ReaderPassword}[user]
	conn, err := ch.Open(&ch.Options{Addr: []string{c.Addr}, Auth: ch.Auth{Database: Database, Username: user, Password: password}})
	if err != nil {
		t.Fatal(err)
	}
	t.Cleanup(func() { _ = conn.Close() })
	return conn
}

// Refresh runs the full rebuild and then the recent refresh, as the consumer's schedule eventually does.
func (c ClickHouse) Refresh(t *testing.T) {
	t.Helper()
	c.RefreshFull(t)
	c.RefreshRecent(t)
}

// RefreshRecent runs every recent refresh (daily_X_mv) now and waits for it.
func (c ClickHouse) RefreshRecent(t *testing.T) { t.Helper(); c.refresh(t, "_mv") }

// RefreshFull runs every full rebuild (daily_X_full_mv) now and waits for it.
func (c ClickHouse) RefreshFull(t *testing.T) { t.Helper(); c.refresh(t, "_full_mv") }

// refresh runs the views as the administrator (the services may not). Each refresh is stamped with its start time
// in milliseconds; the short pause keeps two refreshes in a row from sharing a millisecond.
func (c ClickHouse) refresh(t *testing.T, suffix string) {
	t.Helper()
	conn := c.Conn(t, adminUser)
	ctx := context.Background()
	for _, v := range clickhouse.Aggregates {
		if err := conn.Exec(ctx, "SYSTEM WAIT VIEW "+DailyDatabase+"."+v+suffix); err != nil {
			t.Fatalf("wait for %s: %v", v+suffix, err)
		}
		if err := conn.Exec(ctx, "SYSTEM REFRESH VIEW "+DailyDatabase+"."+v+suffix); err != nil {
			t.Fatalf("refresh %s: %v", v+suffix, err)
		}
	}
	for _, v := range clickhouse.Aggregates {
		if err := conn.Exec(ctx, "SYSTEM WAIT VIEW "+DailyDatabase+"."+v+suffix); err != nil {
			t.Fatalf("wait for %s: %v", v+suffix, err)
		}
	}
	time.Sleep(5 * time.Millisecond)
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

	if err := container.CopyFileToContainer(ctx, initScript(t), "/analytics-init.sh", 0o755); err != nil {
		t.Fatalf("copy init script: %v", err)
	}

	code, out, err := container.Exec(ctx, []string{"/analytics-init.sh"}, exec.WithEnv([]string{
		"CLICKHOUSE_HOST=127.0.0.1",
		"CLICKHOUSE_ADMIN_USER=" + adminUser,
		"CLICKHOUSE_ADMIN_PASSWORD=" + adminPassword,
		"CLICKHOUSE_REPLICATED=" + strconv.FormatBool(replicated),
		"ANALYTICS_CLICKHOUSE_WRITER_PASSWORD=" + WriterPassword,
		"ANALYTICS_CLICKHOUSE_READER_PASSWORD=" + ReaderPassword,
	}))
	if err != nil || code != 0 {
		output, _ := io.ReadAll(out)
		t.Fatalf("analytics-init.sh exited %d: %v\n%s", code, err, output)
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

	container, err := tckafka.Run(ctx, KafkaImage, tckafka.WithClusterID("analytics-test"))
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

// initScript is the path of devops/clickhouse/analytics-init.sh, found relative to this file.
func initScript(t *testing.T) string {
	t.Helper()
	_, file, _, _ := runtime.Caller(0)
	// file: <repo>/microservices/Analytics/internal/testsupport/clickhouse.go
	repo := filepath.Join(filepath.Dir(file), "..", "..", "..", "..")
	return filepath.Join(repo, "devops", "clickhouse", "analytics-init.sh")
}

// haProfile is the path of devops/clickhouse/ha/profile.xml.
func haProfile(t *testing.T) string {
	t.Helper()
	return filepath.Join(filepath.Dir(initScript(t)), "ha", "profile.xml")
}
