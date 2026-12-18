package application

import (
	"context"
	"errors"
	"io"
	"log/slog"
	"testing"
	"time"
)

type fakeOnboardingReader struct {
	stats  OnboardingStats
	err    error
	before time.Time
}

func (f *fakeOnboardingReader) VerifiedWithoutWallet(_ context.Context, before time.Time) (OnboardingStats, error) {
	f.before = before
	return f.stats, f.err
}

func TestOnboardingMonitorAsksForCustomersVerifiedBeforeTheThreshold(t *testing.T) {
	now := time.Date(2026, 12, 18, 12, 0, 0, 0, time.UTC)
	oldest := now.Add(-40 * time.Minute)
	reader := &fakeOnboardingReader{stats: OnboardingStats{WithoutWallet: 2, OldestVerifiedOn: &oldest}}
	m := NewOnboardingMonitor(reader, 30*time.Second, 15*time.Minute, func() time.Time { return now }, discard())

	if _, ok := m.Current(); ok {
		t.Fatal("reported before the first check")
	}
	stats, err := m.Refresh(context.Background())
	if err != nil {
		t.Fatal(err)
	}

	if !reader.before.Equal(now.Add(-15 * time.Minute)) {
		t.Fatalf("cutoff = %v, want %v", reader.before, now.Add(-15*time.Minute))
	}
	current, ok := m.Current()
	if !ok || current.WithoutWallet != 2 || stats.WithoutWallet != 2 {
		t.Fatalf("current = %+v, %v", current, ok)
	}
	if age := m.OldestAge(current); age != 40*time.Minute {
		t.Fatalf("oldest age = %v", age)
	}
	if age := m.OldestAge(OnboardingStats{}); age != 0 {
		t.Fatalf("oldest age without any = %v", age)
	}
}

func TestOnboardingMonitorStopsReportingAStaleCheck(t *testing.T) {
	now := time.Date(2026, 12, 18, 12, 0, 0, 0, time.UTC)
	clock := now
	reader := &fakeOnboardingReader{stats: OnboardingStats{WithoutWallet: 1}}
	m := NewOnboardingMonitor(reader, 30*time.Second, 15*time.Minute, func() time.Time { return clock }, discard())
	if _, err := m.Refresh(context.Background()); err != nil {
		t.Fatal(err)
	}

	// ClickHouse went away: the next checks fail and the last answer ages out after five intervals.
	reader.err = errors.New("clickhouse down")
	if _, err := m.Refresh(context.Background()); err == nil {
		t.Fatal("want the error")
	}
	clock = now.Add(2 * time.Minute)
	if _, ok := m.Current(); !ok {
		t.Fatal("a check four intervals old is still reported")
	}
	clock = now.Add(3 * time.Minute)
	if _, ok := m.Current(); ok {
		t.Fatal("a check six intervals old is reported")
	}
}

func TestOnboardingMonitorRunChecksUntilCancelled(t *testing.T) {
	reader := &fakeOnboardingReader{}
	m := NewOnboardingMonitor(reader, time.Hour, 15*time.Minute, nil, discard())
	ctx, cancel := context.WithCancel(context.Background())
	done := make(chan error, 1)
	go func() { done <- m.Run(ctx) }()

	deadline := time.Now().Add(5 * time.Second)
	for {
		if _, ok := m.Current(); ok {
			break
		}
		if time.Now().After(deadline) {
			t.Fatal("Run did not check at once")
		}
		time.Sleep(10 * time.Millisecond)
	}
	cancel()
	if err := <-done; err != nil {
		t.Fatal(err)
	}
}

func discard() *slog.Logger { return slog.New(slog.NewTextHandler(io.Discard, nil)) }
