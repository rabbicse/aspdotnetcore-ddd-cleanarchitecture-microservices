// Package api is the audit trail's read-only HTTP API.
//
//	GET /api/audit?subjectId=&source=&eventName=&from=&to=&limit=&cursor=   one page, newest first
//	GET /api/audit/{eventId}                                                one entry
//	GET /health/live, /health/ready
//
// Errors are RFC 9457 problem details, like the KYC API.
package api

import (
	"context"
	"encoding/json"
	"errors"
	"log/slog"
	"net/http"
	"strconv"
	"time"

	"github.com/rabbicse/aspdotnetcore-ddd-cleanarchitecture-microservices/microservices/Audit/internal/application"
	"github.com/rabbicse/aspdotnetcore-ddd-cleanarchitecture-microservices/microservices/Audit/internal/domain/audit"
)

// Queries is the read use case the API serves.
type Queries interface {
	Search(ctx context.Context, req application.SearchRequest) (application.Page, error)
	Get(ctx context.Context, eventID string) (audit.Entry, bool, error)
}

// ReadyFunc reports whether the service can serve requests.
type ReadyFunc func(ctx context.Context) error

// EntryResponse is one entry on the wire.
type EntryResponse struct {
	EventID    string    `json:"eventId"`
	EventName  string    `json:"eventName"`
	Source     string    `json:"source"`
	SubjectID  string    `json:"subjectId"`
	OccurredOn time.Time `json:"occurredOn"`
	RecordedOn time.Time `json:"recordedOn"`
	Topic      string    `json:"topic"`
	Partition  int32     `json:"partition"`
	Offset     int64     `json:"offset"`
	TraceID    string    `json:"traceId,omitempty"`
}

// PageResponse is one page on the wire.
type PageResponse struct {
	Items      []EntryResponse `json:"items"`
	NextCursor string          `json:"nextCursor,omitempty"`
}

// NewHandler returns the API's routes.
func NewHandler(queries Queries, ready ReadyFunc, log *slog.Logger) http.Handler {
	h := &handler{queries: queries, log: log}

	mux := http.NewServeMux()
	mux.HandleFunc("GET /api/audit", h.search)
	mux.HandleFunc("GET /api/audit/{eventId}", h.get)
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

type handler struct {
	queries Queries
	log     *slog.Logger
}

func (h *handler) search(w http.ResponseWriter, r *http.Request) {
	q := r.URL.Query()

	req := application.SearchRequest{
		SubjectID: q.Get("subjectId"),
		Source:    q.Get("source"),
		EventName: q.Get("eventName"),
		Cursor:    q.Get("cursor"),
	}

	var err error
	if req.From, err = parseTime(q.Get("from")); err != nil {
		badRequest(w, r, "from must be an RFC 3339 time, e.g. 2026-12-16T00:00:00Z")
		return
	}
	if req.To, err = parseTime(q.Get("to")); err != nil {
		badRequest(w, r, "to must be an RFC 3339 time, e.g. 2026-12-17T00:00:00Z")
		return
	}
	if s := q.Get("limit"); s != "" {
		if req.Limit, err = strconv.Atoi(s); err != nil || req.Limit <= 0 {
			badRequest(w, r, "limit must be a positive integer")
			return
		}
	}

	page, err := h.queries.Search(r.Context(), req)
	if err != nil {
		h.fail(w, r, err)
		return
	}

	resp := PageResponse{Items: make([]EntryResponse, 0, len(page.Items)), NextCursor: page.NextCursor}
	for _, e := range page.Items {
		resp.Items = append(resp.Items, toResponse(e))
	}
	writeJSON(w, http.StatusOK, resp)
}

func (h *handler) get(w http.ResponseWriter, r *http.Request) {
	entry, found, err := h.queries.Get(r.Context(), r.PathValue("eventId"))
	if err != nil {
		h.fail(w, r, err)
		return
	}
	if !found {
		problem(w, r, http.StatusNotFound, "Not Found", "No audit entry has this event id.")
		return
	}
	writeJSON(w, http.StatusOK, toResponse(entry))
}

func (h *handler) fail(w http.ResponseWriter, r *http.Request, err error) {
	if errors.Is(err, application.ErrInvalidQuery) {
		badRequest(w, r, err.Error())
		return
	}
	h.log.Error("audit query failed", "path", r.URL.Path, "error", err)
	problem(w, r, http.StatusInternalServerError, "Internal Server Error", "The audit trail could not be read.")
}

func toResponse(e audit.Entry) EntryResponse {
	p := e.Position()
	return EntryResponse{
		EventID:    e.EventID(),
		EventName:  e.EventName(),
		Source:     e.Source(),
		SubjectID:  e.SubjectID(),
		OccurredOn: e.OccurredOn(),
		RecordedOn: e.RecordedOn(),
		Topic:      p.Topic,
		Partition:  p.Partition,
		Offset:     p.Offset,
		TraceID:    e.TraceID(),
	}
}

func parseTime(s string) (time.Time, error) {
	if s == "" {
		return time.Time{}, nil
	}
	return time.Parse(time.RFC3339Nano, s)
}

func badRequest(w http.ResponseWriter, r *http.Request, detail string) {
	problem(w, r, http.StatusBadRequest, "Bad Request", detail)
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
