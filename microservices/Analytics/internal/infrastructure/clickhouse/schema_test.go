package clickhouse

import (
	"strings"
	"testing"
)

func TestStatementsFillEveryPlaceholder(t *testing.T) {
	s := &Store{facts: "analytics", daily: "analytics_daily", every: 30, window: 7, rebuild: 86400}
	stmts := s.Statements()

	// 6 fact tables; per aggregate: drop recent and full view, versions table, create recent and full view, reading view.
	if len(stmts) != 6+len(Aggregates)*6 {
		t.Fatalf("statements = %d", len(stmts))
	}
	for _, stmt := range stmts {
		if strings.ContainsAny(stmt, "{}") || strings.HasSuffix(stmt, ";") {
			t.Errorf("unfilled or unterminated statement:\n%s", stmt)
		}
		if strings.Contains(stmt, "--") {
			t.Errorf("comment left in statement:\n%s", stmt)
		}
	}
	for _, stmt := range stmts[:6] {
		if !strings.Contains(stmt, "analytics.") || strings.Contains(stmt, "analytics_daily.") {
			t.Errorf("a fact table outside the facts database:\n%s", stmt)
		}
	}

	var recent, full int
	for _, stmt := range stmts {
		if !strings.HasPrefix(stmt, "CREATE MATERIALIZED VIEW") {
			continue
		}
		switch {
		case strings.Contains(stmt, "_full_mv"):
			full++
			if !strings.Contains(stmt, "REFRESH EVERY 86400 SECOND APPEND") || !strings.Contains(stmt, "toDateTime(0, 'UTC')") {
				t.Errorf("full rebuild not unbounded every 86400 s:\n%s", stmt)
			}
		case strings.Contains(stmt, "_mv"):
			recent++
			if !strings.Contains(stmt, "REFRESH EVERY 30 SECOND APPEND") ||
				!strings.Contains(stmt, "occurred_on >= toDateTime(toDate(now('UTC')) - 14, 'UTC')") ||
				!strings.Contains(stmt, ">= (toDate(now('UTC')) - 7)") {
				t.Errorf("recent refresh not bounded to 7 days (read 14):\n%s", stmt)
			}
		}
	}
	if recent != len(Aggregates) || full != len(Aggregates) {
		t.Errorf("recent views = %d, full = %d", recent, full)
	}
}
