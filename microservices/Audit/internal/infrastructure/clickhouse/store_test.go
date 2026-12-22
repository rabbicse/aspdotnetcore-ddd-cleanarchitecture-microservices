package clickhouse

import (
	"reflect"
	"strings"
	"testing"
)

func TestReplicatedRewritesEveryEngine(t *testing.T) {
	got := Replicated(schema)
	if !strings.Contains(got, "ENGINE = ReplicatedReplacingMergeTree(first_recorded_rank)") {
		t.Errorf("audit table not replicated:\n%s", got)
	}
	if strings.Count(got, "MergeTree") != strings.Count(schema, "MergeTree") {
		t.Errorf("rewrite changed more than the engine:\n%s", got)
	}

	if got := Replicated(createMigrationsTable); !strings.Contains(got, "ENGINE = ReplicatedMergeTree ORDER BY name") {
		t.Errorf("migrations table not replicated: %s", got)
	}
	if again := Replicated(Replicated(schema)); again != Replicated(schema) {
		t.Error("rewriting twice must change nothing more")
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
	a := DeduplicationToken(table, []string{"e1", "e2"})
	if a != DeduplicationToken(table, []string{"e1", "e2"}) {
		t.Error("the same batch must give the same token (a retry is deduplicated)")
	}
	for _, other := range []string{
		DeduplicationToken(table, []string{"e2", "e1"}),
		DeduplicationToken(table, []string{"e1"}),
		DeduplicationToken(table, []string{"e1e2"}),
		DeduplicationToken("other", []string{"e1", "e2"}),
	} {
		if other == a {
			t.Errorf("a different batch got the same token %s", a)
		}
	}
}
