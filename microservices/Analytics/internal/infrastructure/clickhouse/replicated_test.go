package clickhouse

import (
	"reflect"
	"strings"
	"testing"
)

func TestReplicatedRewritesOnlyTableEngines(t *testing.T) {
	s := &Store{facts: "analytics", daily: "analytics_daily", every: 30, window: 7, rebuild: 86400}
	var tables int
	for _, stmt := range s.Statements() {
		got := Replicated(stmt)
		if !strings.HasPrefix(stmt, "CREATE TABLE") {
			if got != stmt {
				t.Errorf("a statement that is not a CREATE TABLE changed:\n%s", got)
			}
			continue
		}
		tables++
		if !strings.Contains(got, "ENGINE = ReplicatedReplacingMergeTree") {
			t.Errorf("table not replicated:\n%s", got)
		}
		if strings.Contains(stmt, "ReplacingMergeTree(version)") &&
			!strings.Contains(got, "ENGINE = ReplicatedReplacingMergeTree(version)") {
			t.Errorf("version column lost:\n%s", got)
		}
		if Replicated(got) != got {
			t.Errorf("rewriting twice changed it again:\n%s", got)
		}
	}
	if tables != 6+len(Aggregates) {
		t.Errorf("tables = %d", tables)
	}
}

func TestAddrsSplitsTheReplicaList(t *testing.T) {
	cases := map[string][]string{
		"clickhouse:9000":                     {"clickhouse:9000"},
		"clickhouse:9000, clickhouse-2:9000 ": {"clickhouse:9000", "clickhouse-2:9000"},
		"a:1,,b:2,":                           {"a:1", "b:2"},
	}
	for in, want := range cases {
		if got := Addrs(in); !reflect.DeepEqual(got, want) {
			t.Errorf("Addrs(%q) = %v, want %v", in, got, want)
		}
	}
}

func TestDeduplicationTokenFollowsTheBatch(t *testing.T) {
	a := DeduplicationToken("analytics.customer_events", []string{"e1", "e2"})
	if a != DeduplicationToken("analytics.customer_events", []string{"e1", "e2"}) {
		t.Error("the same batch must give the same token (a retry is deduplicated)")
	}
	for _, other := range []string{
		DeduplicationToken("analytics.customer_events", []string{"e2", "e1"}),
		DeduplicationToken("analytics.customer_events", []string{"e1"}),
		DeduplicationToken("analytics.customer_events", []string{"e1e2"}),
		DeduplicationToken("analytics.wallet_operations", []string{"e1", "e2"}),
	} {
		if other == a {
			t.Errorf("a different batch got the same token %s", a)
		}
	}
}
