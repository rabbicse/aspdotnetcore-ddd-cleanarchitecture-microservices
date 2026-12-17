package application_test

import (
	"context"
	"errors"
	"sort"
	"testing"
	"time"

	"github.com/rabbicse/aspdotnetcore-ddd-cleanarchitecture-microservices/microservices/Audit/internal/application"
	"github.com/rabbicse/aspdotnetcore-ddd-cleanarchitecture-microservices/microservices/Audit/internal/domain/audit"
)

var now = time.Date(2026, 12, 16, 10, 0, 0, 0, time.UTC)

// fakeStore is an in-memory Store with the same idempotency contract as the ClickHouse one.
type fakeStore struct {
	entries   map[string]audit.Entry
	appends   int
	appendErr error
}

func newFakeStore() *fakeStore { return &fakeStore{entries: map[string]audit.Entry{}} }

func (s *fakeStore) Append(_ context.Context, entries []audit.Entry) error {
	s.appends++
	if s.appendErr != nil {
		return s.appendErr
	}
	for _, e := range entries {
		if _, ok := s.entries[e.EventID()]; !ok {
			s.entries[e.EventID()] = e
		}
	}
	return nil
}

func (s *fakeStore) Find(_ context.Context, q application.StoreQuery) ([]audit.Entry, error) {
	var out []audit.Entry
	for _, e := range s.entries {
		if q.SubjectID != "" && e.SubjectID() != q.SubjectID {
			continue
		}
		if q.After != nil && !less(e, q.After.OccurredOn, q.After.EventID) {
			continue
		}
		out = append(out, e)
	}
	sort.Slice(out, func(i, j int) bool { return less(out[j], out[i].OccurredOn(), out[i].EventID()) })
	if len(out) > q.Limit {
		out = out[:q.Limit]
	}
	return out, nil
}

func (s *fakeStore) Get(_ context.Context, id string) (audit.Entry, bool, error) {
	e, ok := s.entries[id]
	return e, ok, nil
}

// less reports whether e sorts strictly before (t, id) in newest-first order, i.e. (e.t, e.id) < (t, id).
func less(e audit.Entry, t time.Time, id string) bool {
	if !e.OccurredOn().Equal(t) {
		return e.OccurredOn().Before(t)
	}
	return e.EventID() < id
}

func message(eventID string, offset int64) application.Message {
	return application.Message{
		Headers: map[string]string{
			application.HeaderEventID:     eventID,
			application.HeaderEventName:   "kyc.customer-created.v1",
			application.HeaderOccurredOn:  "2026-12-16T09:30:00.1234567Z",
			application.HeaderTraceParent: "00-4bf92f3577b34da6a3ce929d0e0e4736-00f067aa0ba902b7-01",
		},
		Key:      "6b1d5c1e-8a51-4c43-9d34-3a8f0f1b2c3d",
		Position: audit.Position{Topic: "kyc.customers", Partition: 0, Offset: offset},
	}
}

func TestRecordStoresOneEntryPerEvent(t *testing.T) {
	store := newFakeStore()
	recorder := application.NewRecorder(store, func() time.Time { return now })

	rejected, err := recorder.Record(context.Background(), []application.Message{
		message("11111111-1111-4111-8111-111111111111", 1),
		message("22222222-2222-4222-8222-222222222222", 2),
	})
	if err != nil || len(rejected) != 0 {
		t.Fatalf("Record = %v, %v", rejected, err)
	}

	entry := store.entries["11111111-1111-4111-8111-111111111111"]
	if entry.EventName() != "kyc.customer-created.v1" || entry.SubjectID() != "6b1d5c1e-8a51-4c43-9d34-3a8f0f1b2c3d" {
		t.Errorf("entry = %+v", entry)
	}
	if want := time.Date(2026, 12, 16, 9, 30, 0, 123_000_000, time.UTC); !entry.OccurredOn().Equal(want) {
		t.Errorf("OccurredOn = %v, want %v", entry.OccurredOn(), want)
	}
	if !entry.RecordedOn().Equal(now) {
		t.Errorf("RecordedOn = %v, want %v", entry.RecordedOn(), now)
	}
	if entry.TraceID() != "4bf92f3577b34da6a3ce929d0e0e4736" {
		t.Errorf("TraceID = %q", entry.TraceID())
	}
	if len(store.entries) != 2 || store.appends != 1 {
		t.Errorf("entries = %d, appends = %d; want 2 entries in 1 append", len(store.entries), store.appends)
	}
}

func TestRecordSkipsADuplicateWithinTheBatch(t *testing.T) {
	store := newFakeStore()
	recorder := application.NewRecorder(store, func() time.Time { return now })
	id := "11111111-1111-4111-8111-111111111111"

	if _, err := recorder.Record(context.Background(), []application.Message{message(id, 1), message(id, 7)}); err != nil {
		t.Fatal(err)
	}

	if got := store.entries[id].Position().Offset; got != 1 {
		t.Errorf("kept offset %d, want the first delivery (1)", got)
	}
}

func TestRecordTreatsEventIDsCaseInsensitively(t *testing.T) {
	store := newFakeStore()
	recorder := application.NewRecorder(store, func() time.Time { return now })

	lower := message("abcdef00-1111-4111-8111-111111111111", 1)
	upper := message(" ABCDEF00-1111-4111-8111-111111111111 ", 2)
	if _, err := recorder.Record(context.Background(), []application.Message{lower, upper}); err != nil {
		t.Fatal(err)
	}
	if len(store.entries) != 1 || store.entries["abcdef00-1111-4111-8111-111111111111"].Position().Offset != 1 {
		t.Errorf("entries = %v, want the first delivery only", store.entries)
	}
}

func TestRecordingTheSameEventTwiceKeepsOneEntry(t *testing.T) {
	store := newFakeStore()
	recorder := application.NewRecorder(store, func() time.Time { return now })
	m := message("11111111-1111-4111-8111-111111111111", 1)

	for range 2 {
		if _, err := recorder.Record(context.Background(), []application.Message{m}); err != nil {
			t.Fatal(err)
		}
	}
	if len(store.entries) != 1 {
		t.Errorf("entries = %d, want 1", len(store.entries))
	}
}

func TestRecordRejectsMessagesThatCannotBeAudited(t *testing.T) {
	store := newFakeStore()
	recorder := application.NewRecorder(store, func() time.Time { return now })

	noID := message("", 1)
	badTime := message("33333333-3333-4333-8333-333333333333", 2)
	badTime.Headers[application.HeaderOccurredOn] = "yesterday"
	good := message("44444444-4444-4444-8444-444444444444", 3)

	rejected, err := recorder.Record(context.Background(), []application.Message{noID, badTime, good})
	if err != nil {
		t.Fatal(err)
	}

	if len(rejected) != 2 {
		t.Fatalf("rejected = %d, want 2", len(rejected))
	}
	for _, r := range rejected {
		if !errors.Is(r.Reason, audit.ErrInvalidEntry) {
			t.Errorf("reason = %v, want ErrInvalidEntry", r.Reason)
		}
	}
	if len(store.entries) != 1 {
		t.Errorf("entries = %d, want only the valid one", len(store.entries))
	}
}

func TestRecordKeepsAnEntryWhoseTraceHeaderIsBroken(t *testing.T) {
	store := newFakeStore()
	recorder := application.NewRecorder(store, func() time.Time { return now })
	m := message("11111111-1111-4111-8111-111111111111", 1)
	m.Headers[application.HeaderTraceParent] = "garbage"

	rejected, err := recorder.Record(context.Background(), []application.Message{m})
	if err != nil || len(rejected) != 0 {
		t.Fatalf("Record = %v, %v", rejected, err)
	}
	if store.entries["11111111-1111-4111-8111-111111111111"].TraceID() != "" {
		t.Error("expected an empty trace id")
	}
}

func TestRecordReturnsTheStoreError(t *testing.T) {
	store := newFakeStore()
	store.appendErr = errors.New("clickhouse down")
	recorder := application.NewRecorder(store, func() time.Time { return now })

	_, err := recorder.Record(context.Background(), []application.Message{message("11111111-1111-4111-8111-111111111111", 1)})
	if !errors.Is(err, store.appendErr) {
		t.Fatalf("err = %v, want the store error", err)
	}
}

func TestRecordDoesNotCallTheStoreWhenNothingIsValid(t *testing.T) {
	store := newFakeStore()
	recorder := application.NewRecorder(store, func() time.Time { return now })

	if _, err := recorder.Record(context.Background(), []application.Message{message("", 1)}); err != nil {
		t.Fatal(err)
	}
	if store.appends != 0 {
		t.Errorf("appends = %d, want 0", store.appends)
	}
}

func TestTraceIDFrom(t *testing.T) {
	cases := map[string]string{
		"00-4BF92F3577B34DA6A3CE929D0E0E4736-00f067aa0ba902b7-01": "4bf92f3577b34da6a3ce929d0e0e4736",
		"00-00000000000000000000000000000000-00f067aa0ba902b7-01": "",
		"00-xyz-00f067aa0ba902b7-01":                              "",
		"":                                                        "",
	}
	for in, want := range cases {
		if got := application.TraceIDFrom(in); got != want {
			t.Errorf("TraceIDFrom(%q) = %q, want %q", in, got, want)
		}
	}
}

func seed(t *testing.T, store *fakeStore, n int) {
	t.Helper()
	recorder := application.NewRecorder(store, func() time.Time { return now })
	ids := []string{
		"10000000-0000-4000-8000-000000000001", "10000000-0000-4000-8000-000000000002",
		"10000000-0000-4000-8000-000000000003", "10000000-0000-4000-8000-000000000004",
		"10000000-0000-4000-8000-000000000005",
	}
	for i := range n {
		m := message(ids[i], int64(i))
		m.Headers[application.HeaderOccurredOn] = now.Add(time.Duration(i) * time.Minute).Format(time.RFC3339)
		if _, err := recorder.Record(context.Background(), []application.Message{m}); err != nil {
			t.Fatal(err)
		}
	}
}

func TestSearchPagesNewestFirst(t *testing.T) {
	store := newFakeStore()
	seed(t, store, 5)
	queries := application.NewQueries(store)

	var got []string
	cursor := ""
	for pages := 0; ; pages++ {
		page, err := queries.Search(context.Background(), application.SearchRequest{Limit: 2, Cursor: cursor})
		if err != nil {
			t.Fatal(err)
		}
		for _, e := range page.Items {
			got = append(got, e.EventID()[len(e.EventID())-1:])
		}
		if page.NextCursor == "" {
			if pages != 2 {
				t.Errorf("pages = %d, want 3", pages+1)
			}
			break
		}
		cursor = page.NextCursor
	}

	if want := "54321"; join(got) != want {
		t.Errorf("order = %s, want %s", join(got), want)
	}
}

func TestSearchRejectsBadInput(t *testing.T) {
	queries := application.NewQueries(newFakeStore())
	cases := map[string]application.SearchRequest{
		"limit too big":   {Limit: application.MaxPageSize + 1},
		"negative limit":  {Limit: -1},
		"from after to":   {From: now, To: now.Add(-time.Hour)},
		"bad cursor":      {Cursor: "!!!"},
		"cursor not ours": {Cursor: application.EncodeCursor(application.Cursor{})[:3]},
	}
	for name, req := range cases {
		t.Run(name, func(t *testing.T) {
			if _, err := queries.Search(context.Background(), req); !errors.Is(err, application.ErrInvalidQuery) {
				t.Fatalf("err = %v, want ErrInvalidQuery", err)
			}
		})
	}
}

func TestCursorRoundTrips(t *testing.T) {
	in := application.Cursor{OccurredOn: now.Add(123 * time.Millisecond), EventID: "abc"}
	out, err := application.DecodeCursor(application.EncodeCursor(in))
	if err != nil || !out.OccurredOn.Equal(in.OccurredOn) || out.EventID != in.EventID {
		t.Fatalf("round trip = %+v, %v", out, err)
	}
}

func TestGetNormalizesTheID(t *testing.T) {
	store := newFakeStore()
	seed(t, store, 1)

	_, found, err := application.NewQueries(store).Get(context.Background(), " 10000000-0000-4000-8000-000000000001 ")
	if err != nil || !found {
		t.Fatalf("Get = %v, %v", found, err)
	}
}

func join(s []string) string {
	out := ""
	for _, v := range s {
		out += v
	}
	return out
}
