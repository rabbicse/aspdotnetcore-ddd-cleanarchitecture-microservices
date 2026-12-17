package clickhouse

import (
	"strings"
	"testing"
)

func TestStatementsFillEveryPlaceholder(t *testing.T) {
	s := &Store{facts: "analytics", daily: "analytics_daily", every: 30}
	stmts := s.Statements()

	// 6 fact tables; per aggregate: table, drop view, create view (5 aggregates).
	if len(stmts) != 6+5*3 {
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
	if !strings.Contains(stmts[len(stmts)-1], "REFRESH EVERY 30 SECOND") {
		t.Errorf("refresh interval not applied:\n%s", stmts[len(stmts)-1])
	}
	for _, stmt := range stmts[:6] {
		if !strings.Contains(stmt, "analytics.") || strings.Contains(stmt, "analytics_daily.") {
			t.Errorf("a fact table outside the facts database:\n%s", stmt)
		}
	}
}
