package clickhouse

import (
	"context"
	"math"

	"github.com/rabbicse/aspdotnetcore-ddd-cleanarchitecture-microservices/microservices/Analytics/internal/application"
)

// The reader answers from the daily aggregate tables only, never from the facts: the refreshable views already did
// the de-duplication and the joins. Days are bound as 'YYYY-MM-DD' strings.

func where(r application.Range, currency string) (string, []any) {
	sql := " WHERE day BETWEEN toDate(?) AND toDate(?)"
	args := []any{r.From.Format("2006-01-02"), r.To.Format("2006-01-02")}
	if currency != "" {
		sql += " AND currency = ?"
		args = append(args, currency)
	}
	return sql, args
}

// Volumes implements application.Reader.
func (s *Store) Volumes(ctx context.Context, f application.Filter) ([]application.VolumeRow, error) {
	w, args := where(f.Range, f.Currency)
	rows, err := s.conn.Query(ctx, "SELECT toString(day), operation, currency, sum(operations), sum(amount) FROM "+
		s.daily+".daily_volumes"+w+" GROUP BY day, operation, currency ORDER BY day, operation, currency", args...)
	if err != nil {
		return nil, err
	}
	defer rows.Close()

	var out []application.VolumeRow
	for rows.Next() {
		var r application.VolumeRow
		if err := rows.Scan(&r.Day, &r.Operation, &r.Currency, &r.Count, &r.Amount); err != nil {
			return nil, err
		}
		out = append(out, r)
	}
	return out, rows.Err()
}

// TransferOutcomes implements application.Reader.
func (s *Store) TransferOutcomes(ctx context.Context, f application.Filter) ([]application.TransferOutcomeRow, error) {
	w, args := where(f.Range, f.Currency)
	rows, err := s.conn.Query(ctx, "SELECT outcome, reason_code, currency, sum(transfers), sum(amount), "+
		"avgMerge(decision_avg), quantilesMerge(0.5, 0.95)(decision_q) FROM "+s.daily+".daily_transfers"+w+
		" GROUP BY outcome, reason_code, currency ORDER BY outcome, reason_code, currency", args...)
	if err != nil {
		return nil, err
	}
	defer rows.Close()

	var out []application.TransferOutcomeRow
	for rows.Next() {
		var r application.TransferOutcomeRow
		var avg float64
		var q []float64
		if err := rows.Scan(&r.Outcome, &r.ReasonCode, &r.Currency, &r.Count, &r.Amount, &avg, &q); err != nil {
			return nil, err
		}
		r.Decision = durations(avg, q)
		out = append(out, r)
	}
	return out, rows.Err()
}

// KycFunnel implements application.Reader.
func (s *Store) KycFunnel(ctx context.Context, r application.Range) ([]application.KycDayRow, application.KycDecisionStats, error) {
	w, args := where(r, "")
	rows, err := s.conn.Query(ctx, "SELECT toString(day), sum(registered), sum(verified), sum(rejected), sum(pending), "+
		"sum(deleted) FROM "+s.daily+".daily_kyc"+w+" GROUP BY day ORDER BY day", args...)
	if err != nil {
		return nil, application.KycDecisionStats{}, err
	}
	defer rows.Close()

	var days []application.KycDayRow
	for rows.Next() {
		var d application.KycDayRow
		if err := rows.Scan(&d.Day, &d.Registered, &d.Verified, &d.Rejected, &d.Pending, &d.Deleted); err != nil {
			return nil, application.KycDecisionStats{}, err
		}
		days = append(days, d)
	}
	if err := rows.Err(); err != nil {
		return nil, application.KycDecisionStats{}, err
	}

	var avg float64
	var q []float64
	if err := s.conn.QueryRow(ctx, "SELECT avgMerge(decision_avg), quantilesMerge(0.5, 0.95)(decision_q) FROM "+
		s.daily+".daily_kyc"+w, args...).Scan(&avg, &q); err != nil {
		return nil, application.KycDecisionStats{}, err
	}
	return days, durations(avg, q), nil
}

// Payouts implements application.Reader.
func (s *Store) Payouts(ctx context.Context, f application.Filter) ([]application.PayoutRow, error) {
	w, args := where(f.Range, f.Currency)
	rows, err := s.conn.Query(ctx, "SELECT outcome, reason_code, currency, sum(payouts), sum(amount), sum(attempts), "+
		"max(max_attempts), avgMerge(latency_avg), quantilesMerge(0.5, 0.95)(latency_q) FROM "+s.daily+
		".daily_payouts"+w+" GROUP BY outcome, reason_code, currency ORDER BY outcome, reason_code, currency", args...)
	if err != nil {
		return nil, err
	}
	defer rows.Close()

	var out []application.PayoutRow
	for rows.Next() {
		var r application.PayoutRow
		var attempts uint64
		var avg float64
		var q []float64
		if err := rows.Scan(&r.Outcome, &r.ReasonCode, &r.Currency, &r.Count, &r.Amount, &attempts, &r.MaxAttempts,
			&avg, &q); err != nil {
			return nil, err
		}
		if r.Outcome != "pending" && r.Count > 0 {
			a := float64(attempts) / float64(r.Count)
			r.AvgAttempts = &a
		}
		r.Latency = durations(avg, q)
		out = append(out, r)
	}
	return out, rows.Err()
}

// Screenings implements application.Reader.
func (s *Store) Screenings(ctx context.Context, r application.Range) ([]application.ScreeningRow, error) {
	w, args := where(r, "")
	rows, err := s.conn.Query(ctx, "SELECT subject, outcome, reason_code, sum(screenings) FROM "+s.daily+
		".daily_screenings"+w+" GROUP BY subject, outcome, reason_code ORDER BY subject, outcome, reason_code", args...)
	if err != nil {
		return nil, err
	}
	defer rows.Close()

	var out []application.ScreeningRow
	for rows.Next() {
		var r application.ScreeningRow
		if err := rows.Scan(&r.Subject, &r.Outcome, &r.ReasonCode, &r.Count); err != nil {
			return nil, err
		}
		out = append(out, r)
	}
	return out, rows.Err()
}

// durations turns merged states into JSON-safe values: an empty state merges to NaN, which becomes null.
func durations(avg float64, q []float64) application.Durations {
	var d application.Durations
	d.AvgSeconds = finite(avg)
	if len(q) == 2 {
		d.P50Seconds, d.P95Seconds = finite(q[0]), finite(q[1])
	}
	return d
}

func finite(v float64) *float64 {
	if math.IsNaN(v) || math.IsInf(v, 0) {
		return nil
	}
	v = math.Round(v*1000) / 1000
	return &v
}
