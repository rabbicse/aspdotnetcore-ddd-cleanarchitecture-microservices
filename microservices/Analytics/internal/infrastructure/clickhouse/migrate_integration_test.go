//go:build integration

package clickhouse_test

import (
	"context"
	"os"
	"strings"
	"testing"

	"github.com/rabbicse/aspdotnetcore-ddd-cleanarchitecture-microservices/microservices/Analytics/internal/testsupport"
)

// An existing deployment has the first schema: daily_X was an AggregatingMergeTree filled by a refreshable daily_X_mv.
// The next start's Migrate must replace those objects and keep every fact.
func TestMigrateFromFirstSchema(t *testing.T) {
	server := testsupport.StartClickHouse(t)
	writer := open(t, server.Writer())
	reader := open(t, server.Reader())
	ctx := context.Background()

	// The first schema, created by the writer as the old consumer did (facts.sql has not changed).
	script, err := os.ReadFile("testdata/daily_first_schema.sql")
	if err != nil {
		t.Fatal(err)
	}
	conn := server.Conn(t, "analytics_writer")
	for _, stmt := range writer.Statements()[:6] {
		if err := conn.Exec(ctx, stmt); err != nil {
			t.Fatal(err)
		}
	}
	old := strings.NewReplacer("{facts}", testsupport.Database, "{daily}", testsupport.DailyDatabase, "{refresh}", "3600").
		Replace(string(script))
	for _, stmt := range strings.Split(old, ";\n") {
		if strings.TrimSpace(stripComments(stmt)) == "" {
			continue
		}
		if err := conn.Exec(ctx, stmt); err != nil {
			t.Fatalf("first schema: %v\n%s", err, stmt)
		}
	}
	if err := writer.Append(ctx, storyline(t)); err != nil {
		t.Fatal(err)
	}
	var factsBefore uint64
	if err := conn.QueryRow(ctx, "SELECT count() FROM analytics.wallet_operations").Scan(&factsBefore); err != nil {
		t.Fatal(err)
	}
	if err := reader.Ready(ctx); err == nil {
		t.Error("ready on the first schema: the API would read the old tables")
	}

	for range 2 { // the upgrade, then an ordinary restart
		if err := writer.Migrate(ctx); err != nil {
			t.Fatalf("migrate from the first schema: %v", err)
		}
	}
	if err := reader.Ready(ctx); err != nil {
		t.Fatalf("Ready after the upgrade: %v", err)
	}
	var factsAfter uint64
	if err := conn.QueryRow(ctx, "SELECT count() FROM analytics.wallet_operations").Scan(&factsAfter); err != nil {
		t.Fatal(err)
	}
	if factsAfter != factsBefore {
		t.Errorf("wallet_operations rows %d → %d: the upgrade touched the facts", factsBefore, factsAfter)
	}
	var engines string
	if err := conn.QueryRow(ctx, "SELECT arrayStringConcat(groupArray(name || ':' || engine), ' ') FROM "+
		"(SELECT name, engine FROM system.tables WHERE database = 'analytics_daily' AND name IN "+
		"('daily_kyc', 'daily_kyc_mv', 'daily_kyc_full_mv', 'daily_kyc_versions') ORDER BY name)").Scan(&engines); err != nil {
		t.Fatal(err)
	}
	if engines != "daily_kyc:View daily_kyc_full_mv:MaterializedView daily_kyc_mv:MaterializedView daily_kyc_versions:ReplacingMergeTree" {
		t.Errorf("objects after the upgrade: %s", engines)
	}

	server.Refresh(t)
	assertStoryline(t, reader)
}

func stripComments(stmt string) string {
	var b strings.Builder
	for _, line := range strings.Split(stmt, "\n") {
		if !strings.HasPrefix(strings.TrimSpace(line), "--") {
			b.WriteString(line + "\n")
		}
	}
	return b.String()
}
