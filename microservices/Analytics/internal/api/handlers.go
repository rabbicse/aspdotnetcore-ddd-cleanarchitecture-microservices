// Package api is the analytics service's read-only HTTP API.
//
//	GET /api/analytics/overview?from=&to=&currency=            headline numbers
//	GET /api/analytics/volumes?from=&to=&currency=             daily wallet openings, top-ups, transfers, withdrawals
//	GET /api/analytics/transfers/outcomes?from=&to=&currency=  transfers by outcome and reason, time to decision
//	GET /api/analytics/kyc/funnel?from=&to=                    registration cohorts: verified, rejected, pending
//	GET /api/analytics/payouts?from=&to=&currency=             payouts by outcome: success rate, attempts, latency
//	GET /api/analytics/screenings?from=&to=                    screenings by subject, outcome and reason
//	GET /health/live, /health/ready
//
// from and to are UTC days (YYYY-MM-DD), both inclusive; the default is the last 30 days. Amounts are minor units.
// Errors are RFC 9457 problem details, like the .NET APIs.
package api

import (
	"context"
	"encoding/json"
	"errors"
	"log/slog"
	"net/http"
	"time"

	"github.com/rabbicse/aspdotnetcore-ddd-cleanarchitecture-microservices/microservices/Analytics/internal/application"
)

// Permission is what a token must carry to read analytics when auth is on.
const Permission = "analytics:read"

// Queries is the read use case the API serves.
type Queries interface {
	Overview(ctx context.Context, req application.RangeRequest) (application.Overview, error)
	Volumes(ctx context.Context, req application.RangeRequest) (application.Volumes, error)
	TransferOutcomes(ctx context.Context, req application.RangeRequest) (application.TransferOutcomes, error)
	KycFunnel(ctx context.Context, req application.RangeRequest) (application.KycFunnel, error)
	Payouts(ctx context.Context, req application.RangeRequest) (application.Payouts, error)
	Screenings(ctx context.Context, req application.RangeRequest) (application.Screenings, error)
}

// ReadyFunc reports whether the service can serve requests.
type ReadyFunc func(ctx context.Context) error

// Middleware wraps the analytics endpoints (token verification); nil means none.
type Middleware func(http.Handler) http.Handler

// NewHandler returns the API's routes. guard protects /api/analytics/*; the health endpoints stay open.
func NewHandler(queries Queries, ready ReadyFunc, guard Middleware, log *slog.Logger) http.Handler {
	if guard == nil {
		guard = func(h http.Handler) http.Handler { return h }
	}

	mux := http.NewServeMux()
	route := func(pattern string, query func(context.Context, application.RangeRequest) (any, error)) {
		mux.Handle("GET "+pattern, guard(http.HandlerFunc(func(w http.ResponseWriter, r *http.Request) {
			q := r.URL.Query()
			result, err := query(r.Context(), application.RangeRequest{
				From: q.Get("from"), To: q.Get("to"), Currency: q.Get("currency"),
			})
			if err != nil {
				fail(w, r, log, err)
				return
			}
			writeJSON(w, http.StatusOK, result)
		})))
	}

	route("/api/analytics/overview", func(ctx context.Context, req application.RangeRequest) (any, error) {
		return queries.Overview(ctx, req)
	})
	route("/api/analytics/volumes", func(ctx context.Context, req application.RangeRequest) (any, error) {
		return queries.Volumes(ctx, req)
	})
	route("/api/analytics/transfers/outcomes", func(ctx context.Context, req application.RangeRequest) (any, error) {
		return queries.TransferOutcomes(ctx, req)
	})
	route("/api/analytics/kyc/funnel", func(ctx context.Context, req application.RangeRequest) (any, error) {
		return queries.KycFunnel(ctx, req)
	})
	route("/api/analytics/payouts", func(ctx context.Context, req application.RangeRequest) (any, error) {
		return queries.Payouts(ctx, req)
	})
	route("/api/analytics/screenings", func(ctx context.Context, req application.RangeRequest) (any, error) {
		return queries.Screenings(ctx, req)
	})

	mux.Handle("GET /health/live", http.HandlerFunc(func(w http.ResponseWriter, _ *http.Request) {
		w.WriteHeader(http.StatusOK)
	}))
	mux.Handle("GET /health/ready", ReadyHandler(ready, log))
	return mux
}

// ReadyHandler answers 200 when ready returns nil and 503 otherwise.
func ReadyHandler(ready ReadyFunc, log *slog.Logger) http.Handler {
	return http.HandlerFunc(func(w http.ResponseWriter, r *http.Request) {
		ctx, cancel := context.WithTimeout(r.Context(), 3*time.Second)
		defer cancel()

		if err := ready(ctx); err != nil {
			log.Warn("not ready", "error", err)
			w.WriteHeader(http.StatusServiceUnavailable)
			return
		}
		w.WriteHeader(http.StatusOK)
	})
}

func fail(w http.ResponseWriter, r *http.Request, log *slog.Logger, err error) {
	if errors.Is(err, application.ErrInvalidQuery) {
		problem(w, r, http.StatusBadRequest, "Bad Request", err.Error())
		return
	}
	log.Error("analytics query failed", "path", r.URL.Path, "error", err)
	problem(w, r, http.StatusInternalServerError, "Internal Server Error", "The analytics store could not be read.")
}

func problem(w http.ResponseWriter, r *http.Request, status int, title, detail string) {
	w.Header().Set("Content-Type", "application/problem+json")
	w.WriteHeader(status)
	_ = json.NewEncoder(w).Encode(map[string]any{
		"type":     "https://tools.ietf.org/html/rfc9110#section-15",
		"title":    title,
		"status":   status,
		"detail":   detail,
		"instance": r.URL.Path,
	})
}

func writeJSON(w http.ResponseWriter, status int, v any) {
	w.Header().Set("Content-Type", "application/json")
	w.WriteHeader(status)
	_ = json.NewEncoder(w).Encode(v)
}
