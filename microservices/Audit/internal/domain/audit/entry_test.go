package audit_test

import (
	"errors"
	"strings"
	"testing"
	"time"

	"github.com/rabbicse/aspdotnetcore-ddd-cleanarchitecture-microservices/microservices/Audit/internal/domain/audit"
)

var (
	occurred = time.Date(2026, 12, 16, 9, 30, 0, 0, time.UTC)
	recorded = occurred.Add(2 * time.Second)
)

func validParams() audit.NewEntryParams {
	return audit.NewEntryParams{
		EventID:    "3F2504E0-4F89-41D3-9A0C-0305E82C3301",
		EventName:  "kyc.customer-created.v1",
		SubjectID:  "6b1d5c1e-8a51-4c43-9d34-3a8f0f1b2c3d",
		OccurredOn: occurred,
		RecordedOn: recorded,
		Position:   audit.Position{Topic: "kyc.customers", Partition: 2, Offset: 41},
		TraceID:    "4BF92F3577B34DA6A3CE929D0E0E4736",
	}
}

func TestNewEntryNormalizesAndDerivesTheSource(t *testing.T) {
	entry, err := audit.NewEntry(validParams())
	if err != nil {
		t.Fatalf("NewEntry: %v", err)
	}

	if got, want := entry.EventID(), "3f2504e0-4f89-41d3-9a0c-0305e82c3301"; got != want {
		t.Errorf("EventID = %q, want %q", got, want)
	}
	if got, want := entry.Source(), "kyc"; got != want {
		t.Errorf("Source = %q, want %q", got, want)
	}
	if got, want := entry.TraceID(), "4bf92f3577b34da6a3ce929d0e0e4736"; got != want {
		t.Errorf("TraceID = %q, want %q", got, want)
	}
	if got := entry.Position(); got.Topic != "kyc.customers" || got.Partition != 2 || got.Offset != 41 {
		t.Errorf("Position = %+v", got)
	}
}

func TestNewEntryConvertsTimesToUTC(t *testing.T) {
	p := validParams()
	dhaka := time.FixedZone("BST", 6*60*60)
	p.OccurredOn = occurred.In(dhaka)

	entry, err := audit.NewEntry(p)
	if err != nil {
		t.Fatalf("NewEntry: %v", err)
	}
	if entry.OccurredOn().Location() != time.UTC || !entry.OccurredOn().Equal(occurred) {
		t.Errorf("OccurredOn = %v, want %v in UTC", entry.OccurredOn(), occurred)
	}
}

func TestNewEntryAllowsAnEmptySubjectAndTrace(t *testing.T) {
	p := validParams()
	p.SubjectID = ""
	p.TraceID = ""

	if _, err := audit.NewEntry(p); err != nil {
		t.Fatalf("NewEntry: %v", err)
	}
}

func TestNewEntryRejectsInvalidInput(t *testing.T) {
	cases := map[string]func(*audit.NewEntryParams){
		"missing event id":          func(p *audit.NewEntryParams) { p.EventID = "" },
		"event id not a uuid":       func(p *audit.NewEntryParams) { p.EventID = "not-a-uuid" },
		"zero event id":             func(p *audit.NewEntryParams) { p.EventID = "00000000-0000-0000-0000-000000000000" },
		"missing event name":        func(p *audit.NewEntryParams) { p.EventName = "" },
		"unversioned event name":    func(p *audit.NewEntryParams) { p.EventName = "kyc.customer-created" },
		"event name without source": func(p *audit.NewEntryParams) { p.EventName = "customer-created.v1" },
		"upper-case event name":     func(p *audit.NewEntryParams) { p.EventName = "KYC.Customer-Created.v1" },
		"subject id too long":       func(p *audit.NewEntryParams) { p.SubjectID = strings.Repeat("x", audit.MaxSubjectIDLength+1) },
		"missing occurred-on":       func(p *audit.NewEntryParams) { p.OccurredOn = time.Time{} },
		"missing recorded-on":       func(p *audit.NewEntryParams) { p.RecordedOn = time.Time{} },
		"missing topic":             func(p *audit.NewEntryParams) { p.Position.Topic = " " },
		"negative offset":           func(p *audit.NewEntryParams) { p.Position.Offset = -1 },
		"malformed trace id":        func(p *audit.NewEntryParams) { p.TraceID = "abc" },
	}

	for name, mutate := range cases {
		t.Run(name, func(t *testing.T) {
			p := validParams()
			mutate(&p)

			_, err := audit.NewEntry(p)
			if !errors.Is(err, audit.ErrInvalidEntry) {
				t.Fatalf("err = %v, want ErrInvalidEntry", err)
			}
		})
	}
}

func TestRestoreDerivesTheSource(t *testing.T) {
	entry := audit.Restore("id", "wallet.opened.v1", "w-1", occurred, recorded, audit.Position{Topic: "wallet.events"}, "")
	if entry.Source() != "wallet" {
		t.Errorf("Source = %q, want wallet", entry.Source())
	}
}
