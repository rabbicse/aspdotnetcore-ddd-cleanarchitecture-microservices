package http_test

import (
	"context"
	"encoding/json"
	"errors"
	"io"
	"log/slog"
	"net/http"
	"net/http/httptest"
	"strings"
	"testing"
	"time"

	sandboxhttp "github.com/rabbicse/aspdotnetcore-ddd-cleanarchitecture-microservices/tools/message-sandbox/internal/adapters/http"
	"github.com/rabbicse/aspdotnetcore-ddd-cleanarchitecture-microservices/tools/message-sandbox/internal/adapters/store/memory"
	"github.com/rabbicse/aspdotnetcore-ddd-cleanarchitecture-microservices/tools/message-sandbox/internal/app"
	"github.com/rabbicse/aspdotnetcore-ddd-cleanarchitecture-microservices/tools/message-sandbox/internal/domain"
)

const webApp = "http://localhost:13080"

var at = time.Date(2026, 12, 16, 9, 30, 0, 0, time.UTC)

type brokenStore struct{ *memory.Store }

func (brokenStore) Ping(context.Context) error { return errors.New("down") }
func (brokenStore) List(context.Context, domain.Filter) ([]domain.Message, error) {
	return nil, errors.New("down")
}

func setup(t *testing.T) (http.Handler, *app.Service) {
	t.Helper()
	n := 0
	svc := app.NewService(memory.New(100),
		app.WithClock(func() time.Time { n++; return at.Add(time.Duration(n) * time.Second) }))
	return sandboxhttp.NewHandler(svc, []string{webApp}, slog.New(slog.NewTextHandler(io.Discard, nil))), svc
}

func do(h http.Handler, method, target, body string, header ...string) *httptest.ResponseRecorder {
	req := httptest.NewRequest(method, target, strings.NewReader(body))
	for i := 0; i+1 < len(header); i += 2 {
		req.Header.Set(header[i], header[i+1])
	}
	rec := httptest.NewRecorder()
	h.ServeHTTP(rec, req)
	return rec
}

func seed(t *testing.T, svc *app.Service) {
	t.Helper()
	ctx := context.Background()
	if _, err := svc.ReceiveEmail(ctx, app.Email{From: "no-reply@wallet.example", To: []string{"customer-1@wallet.example"}, Subject: "Welcome", Text: "t", HTML: "<p>h</p>"}); err != nil {
		t.Fatal(err)
	}
	if _, err := svc.ReceiveEmail(ctx, app.Email{From: "no-reply@wallet.example", To: []string{"customer-2@wallet.example"}, Subject: "Topped up", Text: "t"}); err != nil {
		t.Fatal(err)
	}
	if _, err := svc.SendSMS(ctx, app.SMS{To: "customer-1@wallet.example", Text: "code"}); err != nil {
		t.Fatal(err)
	}
}

func decodeList(t *testing.T, rec *httptest.ResponseRecorder) sandboxhttp.ListResponse {
	t.Helper()
	var resp sandboxhttp.ListResponse
	if err := json.NewDecoder(rec.Body).Decode(&resp); err != nil {
		t.Fatal(err)
	}
	return resp
}

func TestListIsNewestFirstAndFiltersByRecipientAndChannel(t *testing.T) {
	h, svc := setup(t)
	seed(t, svc)

	rec := do(h, http.MethodGet, "/api/messages", "")
	if rec.Code != http.StatusOK {
		t.Fatalf("status %d", rec.Code)
	}
	all := decodeList(t, rec)
	if len(all.Items) != 3 || all.Items[0].Channel != "sms" || all.Items[2].Subject != "Welcome" {
		t.Fatalf("items = %+v", all.Items)
	}

	mine := decodeList(t, do(h, http.MethodGet, "/api/messages?to=CUSTOMER-1@wallet.example&channel=email", ""))
	if len(mine.Items) != 1 || mine.Items[0].HTML != "<p>h</p>" || mine.Items[0].To[0] != "customer-1@wallet.example" {
		t.Fatalf("items = %+v", mine.Items)
	}

	one := decodeList(t, do(h, http.MethodGet, "/api/messages?limit=1", ""))
	if len(one.Items) != 1 {
		t.Fatalf("limit ignored: %d", len(one.Items))
	}
}

func TestListRejectsBadParameters(t *testing.T) {
	h, _ := setup(t)
	for _, target := range []string{"/api/messages?channel=fax", "/api/messages?limit=0", "/api/messages?limit=x"} {
		rec := do(h, http.MethodGet, target, "")
		if rec.Code != http.StatusBadRequest || rec.Header().Get("Content-Type") != "application/problem+json" {
			t.Errorf("%s: status %d, content type %q", target, rec.Code, rec.Header().Get("Content-Type"))
		}
	}
}

func TestGetOneAndNotFound(t *testing.T) {
	h, svc := setup(t)
	m, _ := svc.SendSMS(context.Background(), app.SMS{To: "+8801700000000", Text: "hi"})

	rec := do(h, http.MethodGet, "/api/messages/"+m.ID, "")
	var got sandboxhttp.MessageResponse
	_ = json.NewDecoder(rec.Body).Decode(&got)
	if rec.Code != http.StatusOK || got.ID != m.ID || got.Text != "hi" || !got.ReceivedOn.Equal(m.ReceivedOn) {
		t.Fatalf("status %d, got %+v", rec.Code, got)
	}

	rec = do(h, http.MethodGet, "/api/messages/nope", "")
	if rec.Code != http.StatusNotFound || rec.Header().Get("Content-Type") != "application/problem+json" {
		t.Fatalf("status %d", rec.Code)
	}
}

func TestDeleteClearsEverything(t *testing.T) {
	h, svc := setup(t)
	seed(t, svc)

	if rec := do(h, http.MethodDelete, "/api/messages", ""); rec.Code != http.StatusNoContent {
		t.Fatalf("status %d", rec.Code)
	}
	if got := decodeList(t, do(h, http.MethodGet, "/api/messages", "")); len(got.Items) != 0 {
		t.Fatalf("items left: %d", len(got.Items))
	}
}

func TestSendSMS(t *testing.T) {
	h, _ := setup(t)

	rec := do(h, http.MethodPost, "/sms/send", `{"to":"+8801700000000","text":"Your code is 1234","from":"Wallet"}`)
	var got sandboxhttp.MessageResponse
	_ = json.NewDecoder(rec.Body).Decode(&got)
	if rec.Code != http.StatusCreated || got.Channel != "sms" || got.From != "Wallet" || got.To[0] != "+8801700000000" {
		t.Fatalf("status %d, got %+v", rec.Code, got)
	}

	for _, body := range []string{`{"to":"","text":"x"}`, `{"to":"+1","text":""}`, `not json`} {
		if rec := do(h, http.MethodPost, "/sms/send", body); rec.Code != http.StatusBadRequest {
			t.Errorf("%s: status %d", body, rec.Code)
		}
	}
}

func TestCORSAllowsOnlyTheConfiguredOriginToRead(t *testing.T) {
	h, _ := setup(t)

	rec := do(h, http.MethodGet, "/api/messages", "", "Origin", webApp)
	if rec.Header().Get("Access-Control-Allow-Origin") != webApp {
		t.Fatalf("allowed origin missing: %v", rec.Header())
	}

	rec = do(h, http.MethodGet, "/api/messages", "", "Origin", "http://evil.test")
	if rec.Header().Get("Access-Control-Allow-Origin") != "" {
		t.Fatal("another origin was allowed")
	}

	rec = do(h, http.MethodOptions, "/api/messages", "", "Origin", webApp, "Access-Control-Request-Method", "GET")
	if rec.Code != http.StatusNoContent || rec.Header().Get("Access-Control-Allow-Methods") != "GET, OPTIONS" {
		t.Fatalf("preflight: %d %v", rec.Code, rec.Header())
	}

	// The SMS endpoint is for servers, not browsers.
	rec = do(h, http.MethodPost, "/sms/send", `{"to":"+1","text":"x"}`, "Origin", webApp)
	if rec.Header().Get("Access-Control-Allow-Origin") != "" {
		t.Fatal("CORS headers on /sms/send")
	}
}

func TestHealthz(t *testing.T) {
	h, _ := setup(t)
	if rec := do(h, http.MethodGet, "/healthz", ""); rec.Code != http.StatusOK {
		t.Fatalf("status %d", rec.Code)
	}

	broken := sandboxhttp.NewHandler(app.NewService(brokenStore{memory.New(1)}), nil, slog.New(slog.NewTextHandler(io.Discard, nil)))
	if rec := do(broken, http.MethodGet, "/healthz", ""); rec.Code != http.StatusServiceUnavailable {
		t.Fatalf("status %d", rec.Code)
	}
}

func TestInboxPageListsAndEscapes(t *testing.T) {
	h, svc := setup(t)
	_, _ = svc.ReceiveEmail(context.Background(), app.Email{
		From: "a@x.test", To: []string{"customer-1@wallet.example"}, Subject: `<script>alert(1)</script>`,
		Text: "t", HTML: `<p onclick="x()">hi</p>`,
	})

	rec := do(h, http.MethodGet, "/?to=customer-1@wallet.example&channel=email", "")
	body := rec.Body.String()
	if rec.Code != http.StatusOK || !strings.Contains(body, "customer-1@wallet.example") || strings.Contains(body, "<script>alert") {
		t.Fatalf("status %d, body %s", rec.Code, body)
	}
	if !strings.Contains(rec.Header().Get("Content-Security-Policy"), "default-src 'none'") {
		t.Fatal("no CSP on the page")
	}

	list, _ := svc.List(context.Background(), domain.Filter{})
	rec = do(h, http.MethodGet, "/messages/"+list[0].ID, "")
	body = rec.Body.String()
	if rec.Code != http.StatusOK || !strings.Contains(body, `sandbox=""`) || strings.Contains(body, `<p onclick`) {
		t.Fatalf("status %d, body %s", rec.Code, body)
	}

	if rec := do(h, http.MethodGet, "/messages/nope", ""); rec.Code != http.StatusNotFound {
		t.Fatalf("status %d", rec.Code)
	}
}

func TestInboxPageSurvivesABrokenStore(t *testing.T) {
	broken := sandboxhttp.NewHandler(app.NewService(brokenStore{memory.New(1)}), nil, slog.New(slog.NewTextHandler(io.Discard, nil)))
	rec := do(broken, http.MethodGet, "/", "")
	if rec.Code != http.StatusOK || !strings.Contains(rec.Body.String(), "unreachable") {
		t.Fatalf("status %d", rec.Code)
	}
}

func TestClearFromThePageRedirects(t *testing.T) {
	h, svc := setup(t)
	seed(t, svc)
	rec := do(h, http.MethodPost, "/clear", "")
	if rec.Code != http.StatusSeeOther || rec.Header().Get("Location") != "/" {
		t.Fatalf("status %d", rec.Code)
	}
	if list, _ := svc.List(context.Background(), domain.Filter{}); len(list) != 0 {
		t.Fatalf("left %d", len(list))
	}
}
