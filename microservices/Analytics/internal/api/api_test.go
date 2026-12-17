package api_test

import (
	"context"
	"crypto"
	"crypto/rand"
	"crypto/rsa"
	"crypto/sha512"
	"encoding/base64"
	"encoding/json"
	"errors"
	"io"
	"log/slog"
	"math/big"
	"net/http"
	"net/http/httptest"
	"strings"
	"sync/atomic"
	"testing"
	"time"

	"github.com/rabbicse/aspdotnetcore-ddd-cleanarchitecture-microservices/microservices/Analytics/internal/api"
	"github.com/rabbicse/aspdotnetcore-ddd-cleanarchitecture-microservices/microservices/Analytics/internal/application"
)

var quiet = slog.New(slog.NewTextHandler(io.Discard, nil))

type emptyReader struct{ err error }

func (r emptyReader) Volumes(context.Context, application.Filter) ([]application.VolumeRow, error) {
	return []application.VolumeRow{{Day: "2026-12-17", Operation: "top-up", Currency: "BDT", Count: 1, Amount: 100}}, r.err
}
func (r emptyReader) TransferOutcomes(context.Context, application.Filter) ([]application.TransferOutcomeRow, error) {
	return nil, r.err
}
func (r emptyReader) KycFunnel(context.Context, application.Range) ([]application.KycDayRow, application.KycDecisionStats, error) {
	return nil, application.KycDecisionStats{}, r.err
}
func (r emptyReader) Payouts(context.Context, application.Filter) ([]application.PayoutRow, error) {
	return nil, r.err
}
func (r emptyReader) Screenings(context.Context, application.Range) ([]application.ScreeningRow, error) {
	return nil, r.err
}

func handler(reader application.Reader, guard api.Middleware) http.Handler {
	return api.NewHandler(application.NewQueries(reader, nil), func(context.Context) error { return nil }, guard, quiet)
}

func get(t *testing.T, h http.Handler, path, token string) *httptest.ResponseRecorder {
	t.Helper()
	req := httptest.NewRequest(http.MethodGet, path, nil)
	if token != "" {
		req.Header.Set("Authorization", "Bearer "+token)
	}
	rec := httptest.NewRecorder()
	h.ServeHTTP(rec, req)
	return rec
}

func TestEveryEndpointAnswersJSON(t *testing.T) {
	h := handler(emptyReader{}, nil)
	for _, path := range []string{"/api/analytics/overview", "/api/analytics/volumes?currency=BDT",
		"/api/analytics/transfers/outcomes", "/api/analytics/kyc/funnel", "/api/analytics/payouts",
		"/api/analytics/screenings", "/api/analytics/volumes?from=2026-12-01&to=2026-12-17"} {
		rec := get(t, h, path, "")
		if rec.Code != http.StatusOK || !strings.HasPrefix(rec.Header().Get("Content-Type"), "application/json") {
			t.Errorf("%s: %d %s", path, rec.Code, rec.Body)
			continue
		}
		var body map[string]any
		if err := json.Unmarshal(rec.Body.Bytes(), &body); err != nil || body["period"] == nil {
			t.Errorf("%s: body %s", path, rec.Body)
		}
	}
}

func TestBadInputIsAProblem(t *testing.T) {
	rec := get(t, handler(emptyReader{}, nil), "/api/analytics/volumes?from=yesterday", "")
	if rec.Code != http.StatusBadRequest || rec.Header().Get("Content-Type") != "application/problem+json" {
		t.Errorf("%d %s", rec.Code, rec.Body)
	}
}

func TestStoreFailureIsA500WithoutDetails(t *testing.T) {
	rec := get(t, handler(emptyReader{err: errors.New("dial tcp clickhouse:9000: secret detail")}, nil), "/api/analytics/payouts", "")
	if rec.Code != http.StatusInternalServerError || strings.Contains(rec.Body.String(), "secret detail") {
		t.Errorf("%d %s", rec.Code, rec.Body)
	}
}

// ---- auth ----------------------------------------------------------------------------------------------------

const (
	issuer   = "http://localhost:18080"
	audience = "app_wallet"
	kid      = "key-1"
)

type idp struct {
	key    *rsa.PrivateKey
	server *httptest.Server
	reads  atomic.Int32
}

func newIdP(t *testing.T) *idp {
	t.Helper()
	key, err := rsa.GenerateKey(rand.Reader, 2048)
	if err != nil {
		t.Fatal(err)
	}
	p := &idp{key: key}
	p.server = httptest.NewServer(http.HandlerFunc(func(w http.ResponseWriter, r *http.Request) {
		if r.URL.Path != "/.well-known/jwks.json" {
			http.NotFound(w, r)
			return
		}
		p.reads.Add(1)
		_ = json.NewEncoder(w).Encode(map[string]any{"keys": []map[string]string{{
			"kty": "RSA", "kid": kid, "use": "sig", "alg": "RS512",
			"n": b64(key.N.Bytes()), "e": b64(big.NewInt(int64(key.E)).Bytes()),
		}}})
	}))
	t.Cleanup(p.server.Close)
	return p
}

func b64(b []byte) string { return base64.RawURLEncoding.EncodeToString(b) }

func (p *idp) token(t *testing.T, alg, keyID string, claims map[string]any) string {
	t.Helper()
	header, _ := json.Marshal(map[string]string{"alg": alg, "kid": keyID, "typ": "JWT"})
	body, _ := json.Marshal(claims)
	signing := b64(header) + "." + b64(body)
	digest := sha512.Sum512([]byte(signing))
	sig, err := rsa.SignPKCS1v15(rand.Reader, p.key, crypto.SHA512, digest[:])
	if err != nil {
		t.Fatal(err)
	}
	return signing + "." + b64(sig)
}

func claims(mutate func(map[string]any)) map[string]any {
	c := map[string]any{
		"iss": issuer, "sub": "user-1", "aud": audience, "token_use": "access",
		"exp": time.Now().Add(10 * time.Minute).Unix(), "nbf": time.Now().Add(-time.Minute).Unix(),
		"permissions": []string{"kyc:read", api.Permission},
	}
	if mutate != nil {
		mutate(c)
	}
	return c
}

func guarded(p *idp) http.Handler {
	auth := api.NewAuthenticator(api.AuthOptions{
		Authority: p.server.URL, Issuer: issuer, Audiences: []string{audience}, ClockSkew: 5 * time.Second,
		Permission: api.Permission,
	}, quiet)
	return handler(emptyReader{}, auth.Middleware)
}

func TestAuth(t *testing.T) {
	p := newIdP(t)
	h := guarded(p)
	path := "/api/analytics/overview"

	if rec := get(t, h, path, p.token(t, "RS512", kid, claims(nil))); rec.Code != http.StatusOK {
		t.Errorf("valid token: %d %s", rec.Code, rec.Body)
	}
	if rec := get(t, h, path, p.token(t, "RS512", kid, claims(func(c map[string]any) { c["aud"] = []string{"x", audience} }))); rec.Code != http.StatusOK {
		t.Errorf("audience array: %d", rec.Code)
	}

	unauthorized := map[string]string{
		"no token":        "",
		"garbage":         "not.a.token",
		"wrong algorithm": p.token(t, "RS256", kid, claims(nil)),
		"unknown key":     p.token(t, "RS512", "other", claims(nil)),
		"wrong issuer":    p.token(t, "RS512", kid, claims(func(c map[string]any) { c["iss"] = "http://evil" })),
		"wrong audience":  p.token(t, "RS512", kid, claims(func(c map[string]any) { c["aud"] = "other-app" })),
		"expired":         p.token(t, "RS512", kid, claims(func(c map[string]any) { c["exp"] = time.Now().Add(-time.Minute).Unix() })),
		"no expiry":       p.token(t, "RS512", kid, claims(func(c map[string]any) { delete(c, "exp") })),
		"not yet valid":   p.token(t, "RS512", kid, claims(func(c map[string]any) { c["nbf"] = time.Now().Add(time.Minute).Unix() })),
		"id token":        p.token(t, "RS512", kid, claims(func(c map[string]any) { c["token_use"] = "id" })),
	}
	tampered := p.token(t, "RS512", kid, claims(nil))
	parts := strings.Split(tampered, ".")
	forged, _ := json.Marshal(claims(func(c map[string]any) { c["sub"] = "someone-else" }))
	unauthorized["tampered claims"] = parts[0] + "." + b64(forged) + "." + parts[2]

	for name, token := range unauthorized {
		if rec := get(t, h, path, token); rec.Code != http.StatusUnauthorized || rec.Header().Get("WWW-Authenticate") == "" {
			t.Errorf("%s: %d, want 401", name, rec.Code)
		}
	}

	noPermission := p.token(t, "RS512", kid, claims(func(c map[string]any) { c["permissions"] = []string{"kyc:read"} }))
	if rec := get(t, h, path, noPermission); rec.Code != http.StatusForbidden {
		t.Errorf("without analytics:read: %d, want 403", rec.Code)
	}

	if rec := get(t, h, "/health/ready", ""); rec.Code != http.StatusOK {
		t.Errorf("health must stay open: %d", rec.Code)
	}

	// The unknown kid read the JWKS once more at most; repeated unknown kids within 30 s do not hammer Chabi.
	before := p.reads.Load()
	for range 5 {
		get(t, h, path, p.token(t, "RS512", "rotated", claims(nil)))
	}
	if p.reads.Load() != before {
		t.Errorf("JWKS reads went from %d to %d", before, p.reads.Load())
	}
}
