package application_test

import (
	"context"
	"errors"
	"testing"
	"time"

	"github.com/rabbicse/aspdotnetcore-ddd-cleanarchitecture-microservices/microservices/Analytics/internal/application"
)

type fakeReader struct {
	filter    application.Filter
	volumes   []application.VolumeRow
	transfers []application.TransferOutcomeRow
	kyc       []application.KycDayRow
	payouts   []application.PayoutRow
}

func (r *fakeReader) Volumes(_ context.Context, f application.Filter) ([]application.VolumeRow, error) {
	r.filter = f
	return r.volumes, nil
}

func (r *fakeReader) TransferOutcomes(_ context.Context, f application.Filter) ([]application.TransferOutcomeRow, error) {
	return r.transfers, nil
}

func (r *fakeReader) KycFunnel(_ context.Context, rg application.Range) ([]application.KycDayRow, application.KycDecisionStats, error) {
	r.filter.Range = rg
	return r.kyc, application.KycDecisionStats{}, nil
}

func (r *fakeReader) Payouts(_ context.Context, _ application.Filter) ([]application.PayoutRow, error) {
	return r.payouts, nil
}

func (r *fakeReader) Screenings(_ context.Context, _ application.Range) ([]application.ScreeningRow, error) {
	return nil, nil
}

func queries(r *fakeReader) *application.Queries {
	return application.NewQueries(r, func() time.Time { return time.Date(2026, 12, 17, 15, 4, 5, 0, time.UTC) })
}

func TestTheDefaultRangeIsTheLastThirtyDays(t *testing.T) {
	r := &fakeReader{}
	v, err := queries(r).Volumes(context.Background(), application.RangeRequest{})
	if err != nil {
		t.Fatal(err)
	}
	if v.Period.From != "2026-11-18" || v.Period.To != "2026-12-17" {
		t.Errorf("period = %+v", v.Period)
	}
	if !r.filter.Range.To.Equal(time.Date(2026, 12, 17, 0, 0, 0, 0, time.UTC)) {
		t.Errorf("to = %v", r.filter.Range.To)
	}
	if v.Days == nil || v.Totals == nil {
		t.Error("empty lists must be [] in JSON, not null")
	}
}

func TestRangeValidation(t *testing.T) {
	cases := map[string]application.RangeRequest{
		"bad from":        {From: "17/12/2026"},
		"bad to":          {To: "tomorrow"},
		"from after to":   {From: "2026-12-10", To: "2026-12-01"},
		"too long":        {From: "2024-01-01", To: "2026-12-17"},
		"bad currency":    {Currency: "taka"},
		"currency digits": {Currency: "B1T"},
	}
	for name, req := range cases {
		t.Run(name, func(t *testing.T) {
			if _, err := queries(&fakeReader{}).Volumes(context.Background(), req); !errors.Is(err, application.ErrInvalidQuery) {
				t.Fatalf("err = %v, want ErrInvalidQuery", err)
			}
		})
	}

	r := &fakeReader{}
	if _, err := queries(r).Volumes(context.Background(), application.RangeRequest{From: "2026-12-01", To: "2026-12-01", Currency: "bdt"}); err != nil {
		t.Fatal(err)
	}
	if r.filter.Currency != "BDT" {
		t.Errorf("currency = %q, want upper case", r.filter.Currency)
	}
}

func TestOverviewAddsUpTheAggregates(t *testing.T) {
	r := &fakeReader{
		volumes: []application.VolumeRow{
			{Day: "2026-12-16", Operation: "wallet-opened", Currency: "BDT", Count: 2},
			{Day: "2026-12-16", Operation: "top-up", Currency: "BDT", Count: 2, Amount: 300000},
			{Day: "2026-12-17", Operation: "top-up", Currency: "BDT", Count: 1, Amount: 100000},
			{Day: "2026-12-17", Operation: "transfer", Currency: "BDT", Count: 1, Amount: 2500},
			{Day: "2026-12-17", Operation: "withdrawal", Currency: "BDT", Count: 1, Amount: 5000},
		},
		transfers: []application.TransferOutcomeRow{
			{Outcome: "completed", Currency: "BDT", Count: 1, Amount: 2500},
			{Outcome: "rejected", ReasonCode: "amount-over-limit", Currency: "BDT", Count: 2, Amount: 12000000},
			{Outcome: "rejected", ReasonCode: "recipient-flagged", Currency: "BDT", Count: 1, Amount: 100},
		},
		kyc: []application.KycDayRow{
			{Day: "2026-12-16", Registered: 3, Verified: 2, Rejected: 1},
			{Day: "2026-12-17", Registered: 1, Pending: 1},
		},
		payouts: []application.PayoutRow{
			{Outcome: "succeeded", Currency: "BDT", Count: 3},
			{Outcome: "failed", ReasonCode: "bank-declined", Currency: "BDT", Count: 1},
			{Outcome: "pending", Currency: "BDT", Count: 1},
		},
	}

	o, err := queries(r).Overview(context.Background(), application.RangeRequest{})
	if err != nil {
		t.Fatal(err)
	}
	if o.WalletsOpened != 2 || len(o.TopUps) != 1 || o.TopUps[0].Count != 3 || o.TopUps[0].Amount != 400000 {
		t.Errorf("wallets/top-ups = %d %+v", o.WalletsOpened, o.TopUps)
	}
	if len(o.TransfersRejected) != 1 || o.TransfersRejected[0].Count != 3 || o.TransfersRejected[0].Amount != 12000100 {
		t.Errorf("rejected transfers = %+v", o.TransfersRejected)
	}
	if o.Customers.Registered != 4 || o.Customers.Verified != 2 || o.Customers.Rejected != 1 || o.Customers.Pending != 1 {
		t.Errorf("customers = %+v", o.Customers)
	}
	if o.Payouts.Succeeded != 3 || o.Payouts.Failed != 1 || o.Payouts.Pending != 1 || *o.Payouts.SuccessRate != 0.75 {
		t.Errorf("payouts = %+v", o.Payouts)
	}
}

func TestRatesAreNullWithoutData(t *testing.T) {
	f, err := queries(&fakeReader{}).KycFunnel(context.Background(), application.RangeRequest{Currency: "not checked"})
	if err != nil {
		t.Fatal(err)
	}
	if f.VerifiedRate != nil || f.Days == nil {
		t.Errorf("funnel = %+v", f)
	}
}
