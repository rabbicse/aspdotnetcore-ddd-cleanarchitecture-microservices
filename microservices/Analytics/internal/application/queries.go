package application

import (
	"context"
	"errors"
	"fmt"
	"maps"
	"regexp"
	"slices"
	"strings"
	"time"
)

// ErrInvalidQuery is wrapped by every validation failure; the API answers 400.
var ErrInvalidQuery = errors.New("invalid query")

// Query limits.
const (
	DefaultDays = 30
	MaxDays     = 366
	dayLayout   = "2006-01-02"
)

var currencyPattern = regexp.MustCompile(`^[A-Z]{3}$`)

// RangeRequest is a range as the API receives it: two optional days (YYYY-MM-DD, UTC, both inclusive) and an
// optional currency.
type RangeRequest struct {
	From     string
	To       string
	Currency string
}

// Queries reads the daily aggregates.
type Queries struct {
	reader Reader
	now    func() time.Time
}

// NewQueries returns the read use cases over reader.
func NewQueries(reader Reader, now func() time.Time) *Queries {
	if now == nil {
		now = time.Now
	}
	return &Queries{reader: reader, now: now}
}

// Period echoes the range a response covers.
type Period struct {
	From     string `json:"from"`
	To       string `json:"to"`
	Currency string `json:"currency,omitempty"`
}

// Amount is money in minor units of one currency.
type Amount struct {
	Currency string `json:"currency"`
	Count    uint64 `json:"count"`
	Amount   int64  `json:"amount"`
}

// Overview is the headline numbers of the range.
type Overview struct {
	Period    Period `json:"period"`
	Customers struct {
		Registered uint64 `json:"registered"`
		Verified   uint64 `json:"verified"`
		Rejected   uint64 `json:"rejected"`
		Pending    uint64 `json:"pending"`
	} `json:"customers"`
	WalletsOpened      uint64   `json:"walletsOpened"`
	TopUps             []Amount `json:"topUps"`
	TransfersCompleted []Amount `json:"transfersCompleted"`
	TransfersRejected  []Amount `json:"transfersRejected"`
	WithdrawalsPaid    []Amount `json:"withdrawalsCompleted"`
	Payouts            struct {
		Succeeded   uint64   `json:"succeeded"`
		Failed      uint64   `json:"failed"`
		Pending     uint64   `json:"pending"`
		SuccessRate *float64 `json:"successRate"`
	} `json:"payouts"`
}

// Volumes is the daily series of money movements.
type Volumes struct {
	Period Period      `json:"period"`
	Totals []VolumeRow `json:"totals"` // Day is empty
	Days   []VolumeRow `json:"days"`
}

// TransferOutcomes groups the range's transfers (by request day) by how they ended.
type TransferOutcomes struct {
	Period   Period               `json:"period"`
	Outcomes []TransferOutcomeRow `json:"outcomes"`
}

// KycFunnel is the registration cohorts of the range and where they stand now.
type KycFunnel struct {
	Period         Period      `json:"period"`
	Registered     uint64      `json:"registered"`
	Verified       uint64      `json:"verified"`
	Rejected       uint64      `json:"rejected"`
	Pending        uint64      `json:"pending"`
	Deleted        uint64      `json:"deleted"`
	VerifiedRate   *float64    `json:"verifiedRate"` // verified / registered
	TimeToDecision Durations   `json:"timeToDecision"`
	Days           []KycDayRow `json:"days"`
}

// Payouts groups the range's payouts (by request day) by outcome.
type Payouts struct {
	Period      Period      `json:"period"`
	SuccessRate *float64    `json:"successRate"` // succeeded / (succeeded + failed)
	Outcomes    []PayoutRow `json:"outcomes"`
}

// Screenings counts the range's screenings.
type Screenings struct {
	Period   Period         `json:"period"`
	Outcomes []ScreeningRow `json:"outcomes"`
}

// ParseRange validates req. The default is the last DefaultDays days, today included.
func (q *Queries) ParseRange(req RangeRequest) (Filter, Period, error) {
	today := q.now().UTC().Truncate(24 * time.Hour)
	to, err := parseDay("to", req.To, today)
	if err != nil {
		return Filter{}, Period{}, err
	}
	from, err := parseDay("from", req.From, to.AddDate(0, 0, -(DefaultDays-1)))
	if err != nil {
		return Filter{}, Period{}, err
	}
	if from.After(to) {
		return Filter{}, Period{}, fmt.Errorf("%w: from must not be after to", ErrInvalidQuery)
	}
	if days := int(to.Sub(from).Hours()/24) + 1; days > MaxDays {
		return Filter{}, Period{}, fmt.Errorf("%w: the range is %d days; at most %d", ErrInvalidQuery, days, MaxDays)
	}

	currency := strings.ToUpper(strings.TrimSpace(req.Currency))
	if currency != "" && !currencyPattern.MatchString(currency) {
		return Filter{}, Period{}, fmt.Errorf("%w: currency must be an ISO 4217 code such as BDT", ErrInvalidQuery)
	}

	f := Filter{Range: Range{From: from, To: to}, Currency: currency}
	return f, Period{From: from.Format(dayLayout), To: to.Format(dayLayout), Currency: currency}, nil
}

func parseDay(name, value string, fallback time.Time) (time.Time, error) {
	value = strings.TrimSpace(value)
	if value == "" {
		return fallback, nil
	}
	d, err := time.Parse(dayLayout, value)
	if err != nil {
		return time.Time{}, fmt.Errorf("%w: %s must be a day such as 2026-12-17", ErrInvalidQuery, name)
	}
	return d, nil
}

// Overview returns the headline numbers.
func (q *Queries) Overview(ctx context.Context, req RangeRequest) (Overview, error) {
	f, period, err := q.ParseRange(req)
	if err != nil {
		return Overview{}, err
	}
	var o Overview
	o.Period = period

	volumes, err := q.reader.Volumes(ctx, f)
	if err != nil {
		return Overview{}, err
	}
	for _, t := range totals(volumes) {
		a := Amount{Currency: t.Currency, Count: t.Count, Amount: t.Amount}
		switch t.Operation {
		case "wallet-opened":
			o.WalletsOpened += t.Count
		case "top-up":
			o.TopUps = append(o.TopUps, a)
		case "transfer":
			o.TransfersCompleted = append(o.TransfersCompleted, a)
		case "withdrawal":
			o.WithdrawalsPaid = append(o.WithdrawalsPaid, a)
		}
	}

	transfers, err := q.reader.TransferOutcomes(ctx, f)
	if err != nil {
		return Overview{}, err
	}
	rejected := map[string]*Amount{}
	for _, t := range transfers {
		if t.Outcome != "rejected" {
			continue
		}
		if rejected[t.Currency] == nil {
			rejected[t.Currency] = &Amount{Currency: t.Currency}
		}
		rejected[t.Currency].Count += t.Count
		rejected[t.Currency].Amount += t.Amount
	}
	for _, c := range sortedKeys(rejected) {
		o.TransfersRejected = append(o.TransfersRejected, *rejected[c])
	}

	days, _, err := q.reader.KycFunnel(ctx, f.Range)
	if err != nil {
		return Overview{}, err
	}
	for _, d := range days {
		o.Customers.Registered += d.Registered
		o.Customers.Verified += d.Verified
		o.Customers.Rejected += d.Rejected
		o.Customers.Pending += d.Pending
	}

	payouts, err := q.reader.Payouts(ctx, f)
	if err != nil {
		return Overview{}, err
	}
	for _, p := range payouts {
		switch p.Outcome {
		case "succeeded":
			o.Payouts.Succeeded += p.Count
		case "failed":
			o.Payouts.Failed += p.Count
		default:
			o.Payouts.Pending += p.Count
		}
	}
	o.Payouts.SuccessRate = ratio(o.Payouts.Succeeded, o.Payouts.Succeeded+o.Payouts.Failed)

	o.TopUps, o.TransfersCompleted, o.TransfersRejected, o.WithdrawalsPaid =
		nonNil(o.TopUps), nonNil(o.TransfersCompleted), nonNil(o.TransfersRejected), nonNil(o.WithdrawalsPaid)
	return o, nil
}

// Volumes returns the daily series of wallet openings, top-ups, completed transfers and completed withdrawals.
func (q *Queries) Volumes(ctx context.Context, req RangeRequest) (Volumes, error) {
	f, period, err := q.ParseRange(req)
	if err != nil {
		return Volumes{}, err
	}
	rows, err := q.reader.Volumes(ctx, f)
	if err != nil {
		return Volumes{}, err
	}
	if rows == nil {
		rows = []VolumeRow{}
	}
	return Volumes{Period: period, Totals: totals(rows), Days: rows}, nil
}

// TransferOutcomes returns transfers grouped by outcome and reason.
func (q *Queries) TransferOutcomes(ctx context.Context, req RangeRequest) (TransferOutcomes, error) {
	f, period, err := q.ParseRange(req)
	if err != nil {
		return TransferOutcomes{}, err
	}
	rows, err := q.reader.TransferOutcomes(ctx, f)
	if err != nil {
		return TransferOutcomes{}, err
	}
	if rows == nil {
		rows = []TransferOutcomeRow{}
	}
	return TransferOutcomes{Period: period, Outcomes: rows}, nil
}

// KycFunnel returns the registration cohorts.
func (q *Queries) KycFunnel(ctx context.Context, req RangeRequest) (KycFunnel, error) {
	req.Currency = "" // customers have no currency
	f, period, err := q.ParseRange(req)
	if err != nil {
		return KycFunnel{}, err
	}
	days, decision, err := q.reader.KycFunnel(ctx, f.Range)
	if err != nil {
		return KycFunnel{}, err
	}
	out := KycFunnel{Period: period, TimeToDecision: decision, Days: days}
	if out.Days == nil {
		out.Days = []KycDayRow{}
	}
	for _, d := range days {
		out.Registered += d.Registered
		out.Verified += d.Verified
		out.Rejected += d.Rejected
		out.Pending += d.Pending
		out.Deleted += d.Deleted
	}
	out.VerifiedRate = ratio(out.Verified, out.Registered)
	return out, nil
}

// Payouts returns payouts grouped by outcome and reason.
func (q *Queries) Payouts(ctx context.Context, req RangeRequest) (Payouts, error) {
	f, period, err := q.ParseRange(req)
	if err != nil {
		return Payouts{}, err
	}
	rows, err := q.reader.Payouts(ctx, f)
	if err != nil {
		return Payouts{}, err
	}
	if rows == nil {
		rows = []PayoutRow{}
	}
	var succeeded, failed uint64
	for _, r := range rows {
		switch r.Outcome {
		case "succeeded":
			succeeded += r.Count
		case "failed":
			failed += r.Count
		}
	}
	return Payouts{Period: period, SuccessRate: ratio(succeeded, succeeded+failed), Outcomes: rows}, nil
}

// Screenings returns screenings grouped by subject, outcome and reason.
func (q *Queries) Screenings(ctx context.Context, req RangeRequest) (Screenings, error) {
	req.Currency = ""
	f, period, err := q.ParseRange(req)
	if err != nil {
		return Screenings{}, err
	}
	rows, err := q.reader.Screenings(ctx, f.Range)
	if err != nil {
		return Screenings{}, err
	}
	if rows == nil {
		rows = []ScreeningRow{}
	}
	return Screenings{Period: period, Outcomes: rows}, nil
}

// totals sums the daily rows per operation and currency, in first-seen order of (operation, currency).
func totals(rows []VolumeRow) []VolumeRow {
	out := []VolumeRow{}
	index := map[[2]string]int{}
	for _, r := range rows {
		k := [2]string{r.Operation, r.Currency}
		i, ok := index[k]
		if !ok {
			i = len(out)
			index[k] = i
			out = append(out, VolumeRow{Operation: r.Operation, Currency: r.Currency})
		}
		out[i].Count += r.Count
		out[i].Amount += r.Amount
	}
	return out
}

func ratio(part, whole uint64) *float64 {
	if whole == 0 {
		return nil
	}
	r := float64(part) / float64(whole)
	return &r
}

func nonNil(a []Amount) []Amount {
	if a == nil {
		return []Amount{}
	}
	return a
}

func sortedKeys(m map[string]*Amount) []string { return slices.Sorted(maps.Keys(m)) }
