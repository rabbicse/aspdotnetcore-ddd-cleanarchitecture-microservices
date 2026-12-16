package api_test

import (
	"context"
	"encoding/json"
	"errors"
	"io"
	"log/slog"
	"net/http"
	"net/http/httptest"
	"testing"
	"time"

	"github.com/rabbicse/aspdotnetcore-ddd-cleanarchitecture-microservices/microservices/Audit/internal/api"
	"github.com/rabbicse/aspdotnetcore-ddd-cleanarchitecture-microservices/microservices/Audit/internal/application"
	"github.com/rabbicse/aspdotnetcore-ddd-cleanarchitecture-microservices/microservices/Audit/internal/domain/audit"
)

var occurred = time.Date(2026, 12, 16, 9, 30, 0, 0, time.UTC)

type fakeQueries struct {
	lastSearch application.SearchRequest
	page       application.Page
	entry      *audit.Entry
	err        error
}

func (f *fakeQueries) Search(_ context.Context, req application.SearchRequest) (application.Page, error) {
	f.lastSearch = req
	return f.page, f.err
}

func (f *fakeQueries) Get(_ context.Context, _ string) (audit.Entry, bool, error) {
	if f.entry == nil {
		return audit.Entry{}, false, f.err
	}
	return *f.entry, true, f.err
}

func entry() audit.Entry {
	return audit.Restore("3f2504e0-4f89-41d3-9a0c-0305e82c3301", "kyc.customer-created.v1", "c-1", occurred,
		occurred.Add(time.Second), audit.Position{Topic: "kyc.customers", Partition: 1, Offset: 9},
		"4bf92f3577b34da6a3ce929d0e0e4736")
}

func serve(q api.Queries, ready api.ReadyFunc, target string) *httptest.ResponseRecorder {
	if ready == nil {
		ready = func(context.Context) error { return nil }
	}
	rec := httptest.NewRecorder()
	api.NewHandler(q, ready, slog.New(slog.NewTextHandler(io.Discard, nil))).
		ServeHTTP(rec, httptest.NewRequest(http.MethodGet, target, nil))
	return rec
}

func TestSearchPassesFiltersAndReturnsThePage(t *testing.T) {
	q := &fakeQueries{page: application.Page{Items: []audit.Entry{entry()}, NextCursor: "next"}}

	rec := serve(q, nil, "/api/audit?subjectId=c-1&source=kyc&eventName=kyc.customer-created.v1"+
		"&from=2026-12-16T00:00:00Z&to=2026-12-17T00:00:00Z&limit=10&cursor=abc")

	if rec.Code != http.StatusOK {
		t.Fatalf("status = %d: %s", rec.Code, rec.Body)
	}

	want := application.SearchRequest{
		SubjectID: "c-1", Source: "kyc", EventName: "kyc.customer-created.v1",
		From: time.Date(2026, 12, 16, 0, 0, 0, 0, time.UTC), To: time.Date(2026, 12, 17, 0, 0, 0, 0, time.UTC),
		Limit: 10, Cursor: "abc",
	}
	if q.lastSearch != want {
		t.Errorf("search = %+v, want %+v", q.lastSearch, want)
	}

	var page api.PageResponse
	if err := json.Unmarshal(rec.Body.Bytes(), &page); err != nil {
		t.Fatal(err)
	}
	if len(page.Items) != 1 || page.NextCursor != "next" {
		t.Fatalf("page = %+v", page)
	}
	if got := page.Items[0]; got.EventID != "3f2504e0-4f89-41d3-9a0c-0305e82c3301" || got.Source != "kyc" ||
		got.Topic != "kyc.customers" || got.Offset != 9 || got.TraceID == "" {
		t.Errorf("item = %+v", got)
	}
}

func TestSearchReturnsAnEmptyListNotNull(t *testing.T) {
	rec := serve(&fakeQueries{}, nil, "/api/audit")
	if body := rec.Body.String(); body != "{\"items\":[]}\n" {
		t.Errorf("body = %q", body)
	}
}

func TestSearchRejectsBadParameters(t *testing.T) {
	for _, target := range []string{"/api/audit?from=yesterday", "/api/audit?to=x", "/api/audit?limit=0", "/api/audit?limit=x"} {
		t.Run(target, func(t *testing.T) {
			rec := serve(&fakeQueries{}, nil, target)
			if rec.Code != http.StatusBadRequest || rec.Header().Get("Content-Type") != "application/problem+json" {
				t.Errorf("status = %d, content type = %q", rec.Code, rec.Header().Get("Content-Type"))
			}
		})
	}
}

func TestSearchMapsAnInvalidQueryTo400(t *testing.T) {
	rec := serve(&fakeQueries{err: application.ErrInvalidQuery}, nil, "/api/audit")
	if rec.Code != http.StatusBadRequest {
		t.Errorf("status = %d, want 400", rec.Code)
	}
}

func TestSearchHidesStoreErrors(t *testing.T) {
	rec := serve(&fakeQueries{err: errors.New("dial tcp clickhouse:9000: secret detail")}, nil, "/api/audit")
	if rec.Code != http.StatusInternalServerError {
		t.Fatalf("status = %d, want 500", rec.Code)
	}
	var body map[string]any
	_ = json.Unmarshal(rec.Body.Bytes(), &body)
	if body["detail"] != "The audit trail could not be read." {
		t.Errorf("detail = %v", body["detail"])
	}
}

func TestGetReturnsTheEntryOr404(t *testing.T) {
	e := entry()
	if rec := serve(&fakeQueries{entry: &e}, nil, "/api/audit/"+e.EventID()); rec.Code != http.StatusOK {
		t.Errorf("found: status = %d", rec.Code)
	}
	if rec := serve(&fakeQueries{}, nil, "/api/audit/missing"); rec.Code != http.StatusNotFound {
		t.Errorf("missing: status = %d", rec.Code)
	}
}

func TestHealth(t *testing.T) {
	if rec := serve(&fakeQueries{}, nil, "/health/live"); rec.Code != http.StatusOK {
		t.Errorf("live = %d", rec.Code)
	}
	if rec := serve(&fakeQueries{}, nil, "/health/ready"); rec.Code != http.StatusOK {
		t.Errorf("ready = %d", rec.Code)
	}
	down := func(context.Context) error { return errors.New("down") }
	if rec := serve(&fakeQueries{}, down, "/health/ready"); rec.Code != http.StatusServiceUnavailable {
		t.Errorf("ready while down = %d", rec.Code)
	}
}
