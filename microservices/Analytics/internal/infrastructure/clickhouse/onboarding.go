package clickhouse

import (
	"context"
	"time"

	"github.com/rabbicse/aspdotnetcore-ddd-cleanarchitecture-microservices/microservices/Analytics/internal/application"
	"github.com/rabbicse/aspdotnetcore-ddd-cleanarchitecture-microservices/microservices/Analytics/internal/domain/facts"
)

var _ application.OnboardingReader = (*Store)(nil)

// VerifiedWithoutWallet implements application.OnboardingReader. Unlike the dashboard queries it reads the facts, not
// the daily aggregates: it joins the two halves of case 1 by customer id, KYC's kyc.customer-verified.v1
// (customer_events) and Wallet's wallet.opened.v1 (wallet_operations), both read with FINAL so a redelivered event
// counts once. A customer verified twice (details changed, verified again) counts from the first verification; a
// wallet opened at any time, before or after, closes the gap. The reader role may SELECT the facts
// (devops/clickhouse/analytics-init.sh).
func (s *Store) VerifiedWithoutWallet(ctx context.Context, verifiedBefore time.Time) (application.OnboardingStats, error) {
	query := "SELECT count(), minOrNull(verified_on) FROM (" +
		"SELECT customer_id, min(occurred_on) AS verified_on FROM " + s.facts + ".customer_events FINAL " +
		"WHERE event_name = ? GROUP BY customer_id) " +
		"WHERE verified_on <= ? AND customer_id NOT IN (" +
		"SELECT customer_id FROM " + s.facts + ".wallet_operations FINAL WHERE operation = ?)"

	var stats application.OnboardingStats
	var oldest *time.Time
	if err := s.conn.QueryRow(ctx, query,
		application.EventCustomerVerified, verifiedBefore.UTC(), facts.OperationWalletOpened,
	).Scan(&stats.WithoutWallet, &oldest); err != nil {
		return application.OnboardingStats{}, err
	}
	if oldest != nil {
		utc := oldest.UTC()
		stats.OldestVerifiedOn = &utc
	}
	return stats, nil
}
