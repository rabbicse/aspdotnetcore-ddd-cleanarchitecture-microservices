package application

import (
	"context"
	"log/slog"
	"sync/atomic"
	"time"
)

// OnboardingStats is the onboarding gap at one moment: customers KYC verified (kyc.customer-verified.v1) at or before
// a cutoff for whom no wallet was opened (no wallet.opened.v1 with their customer id).
type OnboardingStats struct {
	WithoutWallet uint64
	// OldestVerifiedOn is when the longest-waiting of them was first verified; nil when there is none.
	OldestVerifiedOn *time.Time
}

// OnboardingReader computes OnboardingStats from the facts.
type OnboardingReader interface {
	VerifiedWithoutWallet(ctx context.Context, verifiedBefore time.Time) (OnboardingStats, error)
}

// StaleAfterIntervals: a check older than this many intervals is not reported (the gauges go stale in Prometheus
// instead of repeating an old number), like KYC's and Wallet's stuck monitors.
const StaleAfterIntervals = 5

// OnboardingMonitor checks the onboarding gap every interval and keeps the latest answer for the gauges
// (internal/infrastructure/telemetry). It is the one place that sees both sides of case 1: KYC verifying the customer
// and Wallet opening the wallet, joined by customer id, from the event contract only.
type OnboardingMonitor struct {
	reader     OnboardingReader
	interval   time.Duration
	stuckAfter time.Duration
	now        func() time.Time
	log        *slog.Logger
	latest     atomic.Pointer[onboardingSnapshot]
}

type onboardingSnapshot struct {
	stats   OnboardingStats
	takenAt time.Time
}

// NewOnboardingMonitor checks reader every interval for customers verified more than stuckAfter ago without a wallet.
func NewOnboardingMonitor(reader OnboardingReader, interval, stuckAfter time.Duration, now func() time.Time, log *slog.Logger) *OnboardingMonitor {
	if now == nil {
		now = time.Now
	}
	return &OnboardingMonitor{reader: reader, interval: interval, stuckAfter: stuckAfter, now: now, log: log}
}

// StuckAfter is the threshold.
func (m *OnboardingMonitor) StuckAfter() time.Duration { return m.stuckAfter }

// Refresh checks now and keeps the answer.
func (m *OnboardingMonitor) Refresh(ctx context.Context) (OnboardingStats, error) {
	now := m.now().UTC()
	stats, err := m.reader.VerifiedWithoutWallet(ctx, now.Add(-m.stuckAfter))
	if err != nil {
		return OnboardingStats{}, err
	}
	previous := m.latest.Swap(&onboardingSnapshot{stats: stats, takenAt: now})
	if stats.WithoutWallet > 0 && (previous == nil || previous.stats.WithoutWallet != stats.WithoutWallet) {
		m.log.Warn("verified customers without a wallet", "count", stats.WithoutWallet, "stuckAfter", m.stuckAfter.String())
	}
	return stats, nil
}

// Current is the latest answer and whether it may be reported (there is one, and it is not stale).
func (m *OnboardingMonitor) Current() (OnboardingStats, bool) {
	snapshot := m.latest.Load()
	if snapshot == nil || m.now().UTC().Sub(snapshot.takenAt) > m.interval*StaleAfterIntervals {
		return OnboardingStats{}, false
	}
	return snapshot.stats, true
}

// OldestAge is how long the longest-waiting customer has waited, aged to now (0 without any).
func (m *OnboardingMonitor) OldestAge(stats OnboardingStats) time.Duration {
	if stats.OldestVerifiedOn == nil {
		return 0
	}
	return max(m.now().UTC().Sub(*stats.OldestVerifiedOn), 0)
}

// Run checks every interval until ctx ends. A failed check is logged and tried again at the next tick.
func (m *OnboardingMonitor) Run(ctx context.Context) error {
	ticker := time.NewTicker(m.interval)
	defer ticker.Stop()
	for {
		if _, err := m.Refresh(ctx); err != nil && ctx.Err() == nil {
			m.log.Warn("checking verified customers without a wallet failed; trying again after the interval", "error", err)
		}
		select {
		case <-ctx.Done():
			return nil
		case <-ticker.C:
		}
	}
}
