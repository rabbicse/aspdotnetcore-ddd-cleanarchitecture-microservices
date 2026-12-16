// Package http is the sandbox's HTTP side: the JSON query API, the generic SMS endpoint, the inbox page and /healthz.
//
//	GET    /api/messages?to=&channel=&limit=   newest first
//	GET    /api/messages/{id}
//	DELETE /api/messages                       delete everything
//	POST   /sms/send                           {"to": "...", "text": "...", "from": "..."}
//	GET    /                                   inbox page (server-rendered, no JavaScript)
//	GET    /messages/{id}                      one message
//	POST   /clear                              the page's "delete all" button
//	GET    /healthz
//
// Errors are RFC 9457 problem details. Browsers may call GET /api/* from the configured CORS origins.
package http

import (
	"context"
	"encoding/json"
	"errors"
	"log/slog"
	"net/http"
	"slices"
	"strconv"
	"strings"
	"time"

	"github.com/rabbicse/aspdotnetcore-ddd-cleanarchitecture-microservices/tools/message-sandbox/internal/app"
	"github.com/rabbicse/aspdotnetcore-ddd-cleanarchitecture-microservices/tools/message-sandbox/internal/domain"
)

// Messages is what the HTTP side needs from the app (app.Service).
type Messages interface {
	SendSMS(ctx context.Context, sms app.SMS) (domain.Message, error)
	List(ctx context.Context, f domain.Filter) ([]domain.Message, error)
	Get(ctx context.Context, id string) (domain.Message, error)
	Clear(ctx context.Context) error
	Ready(ctx context.Context) error
}

// MessageResponse is one message on the wire.
type MessageResponse struct {
	ID         string    `json:"id"`
	Channel    string    `json:"channel"`
	From       string    `json:"from"`
	To         []string  `json:"to"`
	Subject    string    `json:"subject"`
	Text       string    `json:"text"`
	HTML       string    `json:"html"`
	ReceivedOn time.Time `json:"receivedOn"`
}

// ListResponse is a list of messages on the wire.
type ListResponse struct {
	Items []MessageResponse `json:"items"`
}

// SMSRequest is the body of POST /sms/send.
type SMSRequest struct {
	From string `json:"from"`
	To   string `json:"to"`
	Text string `json:"text"`
}

const maxSMSBody = 64 << 10

// NewHandler returns every route. corsOrigins may call GET /api/* from a browser.
func NewHandler(messages Messages, corsOrigins []string, log *slog.Logger) http.Handler {
	h := &handler{messages: messages, log: log, pages: mustParsePages()}

	mux := http.NewServeMux()
	mux.HandleFunc("GET /api/messages", h.list)
	mux.HandleFunc("GET /api/messages/{id}", h.get)
	mux.HandleFunc("DELETE /api/messages", h.clear)
	mux.HandleFunc("POST /sms/send", h.sendSMS)
	mux.HandleFunc("GET /healthz", h.health)
	mux.HandleFunc("GET /{$}", h.inboxPage)
	mux.HandleFunc("GET /messages/{id}", h.messagePage)
	mux.HandleFunc("POST /clear", h.clearFromPage)
	return cors(corsOrigins, mux)
}

type handler struct {
	messages Messages
	log      *slog.Logger
	pages    pages
}

func (h *handler) list(w http.ResponseWriter, r *http.Request) {
	f, ok := h.filter(w, r)
	if !ok {
		return
	}
	items, err := h.messages.List(r.Context(), f)
	if err != nil {
		h.fail(w, r, err)
		return
	}
	resp := ListResponse{Items: make([]MessageResponse, 0, len(items))}
	for _, m := range items {
		resp.Items = append(resp.Items, toResponse(m))
	}
	writeJSON(w, http.StatusOK, resp)
}

func (h *handler) get(w http.ResponseWriter, r *http.Request) {
	m, err := h.messages.Get(r.Context(), r.PathValue("id"))
	if err != nil {
		h.fail(w, r, err)
		return
	}
	writeJSON(w, http.StatusOK, toResponse(m))
}

func (h *handler) clear(w http.ResponseWriter, r *http.Request) {
	if err := h.messages.Clear(r.Context()); err != nil {
		h.fail(w, r, err)
		return
	}
	w.WriteHeader(http.StatusNoContent)
}

func (h *handler) sendSMS(w http.ResponseWriter, r *http.Request) {
	var req SMSRequest
	if err := json.NewDecoder(http.MaxBytesReader(w, r.Body, maxSMSBody)).Decode(&req); err != nil {
		problem(w, r, http.StatusBadRequest, "Invalid request", "the body must be JSON: {\"to\": \"...\", \"text\": \"...\"}")
		return
	}
	m, err := h.messages.SendSMS(r.Context(), app.SMS{From: req.From, To: req.To, Text: req.Text})
	if err != nil {
		h.fail(w, r, err)
		return
	}
	h.log.Info("sms received", "id", m.ID)
	writeJSON(w, http.StatusCreated, toResponse(m))
}

func (h *handler) health(w http.ResponseWriter, r *http.Request) {
	ctx, cancel := context.WithTimeout(r.Context(), 3*time.Second)
	defer cancel()
	if err := h.messages.Ready(ctx); err != nil {
		h.log.Warn("not ready", "error", err)
		problem(w, r, http.StatusServiceUnavailable, "Not ready", "the message store is unreachable")
		return
	}
	writeJSON(w, http.StatusOK, map[string]string{"status": "ok"})
}

// filter reads ?to=&channel=&limit=; on a bad value it writes a 400 and returns false.
func (h *handler) filter(w http.ResponseWriter, r *http.Request) (domain.Filter, bool) {
	q := r.URL.Query()
	channel, err := domain.ParseChannel(q.Get("channel"))
	if err != nil {
		problem(w, r, http.StatusBadRequest, "Invalid request", "channel must be email or sms")
		return domain.Filter{}, false
	}
	f := domain.Filter{To: q.Get("to"), Channel: channel}
	if s := q.Get("limit"); s != "" {
		if f.Limit, err = strconv.Atoi(s); err != nil || f.Limit <= 0 {
			problem(w, r, http.StatusBadRequest, "Invalid request", "limit must be a positive integer")
			return domain.Filter{}, false
		}
	}
	return f, true
}

func (h *handler) fail(w http.ResponseWriter, r *http.Request, err error) {
	switch {
	case errors.Is(err, domain.ErrNotFound):
		problem(w, r, http.StatusNotFound, "Not found", "no message with this id")
	case errors.Is(err, domain.ErrInvalid):
		problem(w, r, http.StatusBadRequest, "Invalid request", err.Error())
	default:
		h.log.Error("request failed", "path", r.URL.Path, "error", err)
		problem(w, r, http.StatusInternalServerError, "Internal error", "the request could not be completed")
	}
}

func toResponse(m domain.Message) MessageResponse {
	return MessageResponse{
		ID: m.ID, Channel: string(m.Channel), From: m.From, To: slices.Clone(m.To),
		Subject: m.Subject, Text: m.Text, HTML: m.HTML, ReceivedOn: m.ReceivedOn.UTC(),
	}
}

func writeJSON(w http.ResponseWriter, status int, v any) {
	w.Header().Set("Content-Type", "application/json; charset=utf-8")
	w.WriteHeader(status)
	_ = json.NewEncoder(w).Encode(v)
}

func problem(w http.ResponseWriter, r *http.Request, status int, title, detail string) {
	w.Header().Set("Content-Type", "application/problem+json")
	w.WriteHeader(status)
	_ = json.NewEncoder(w).Encode(map[string]any{
		"type": "about:blank", "title": title, "status": status, "detail": detail, "instance": r.URL.Path,
	})
}

// cors lets the listed origins read the API from a browser: GET only, preflights answered here.
func cors(origins []string, next http.Handler) http.Handler {
	allowed := make(map[string]bool, len(origins))
	for _, o := range origins {
		allowed[strings.TrimRight(strings.TrimSpace(o), "/")] = true
	}
	return http.HandlerFunc(func(w http.ResponseWriter, r *http.Request) {
		if !strings.HasPrefix(r.URL.Path, "/api/") {
			next.ServeHTTP(w, r)
			return
		}
		origin := r.Header.Get("Origin")
		if origin != "" {
			w.Header().Add("Vary", "Origin")
		}
		ok := origin != "" && allowed[origin]
		if ok {
			w.Header().Set("Access-Control-Allow-Origin", origin)
		}
		if r.Method == http.MethodOptions {
			if ok {
				w.Header().Set("Access-Control-Allow-Methods", "GET, OPTIONS")
				w.Header().Set("Access-Control-Allow-Headers", "Accept, Content-Type")
				w.Header().Set("Access-Control-Max-Age", "600")
			}
			w.WriteHeader(http.StatusNoContent)
			return
		}
		next.ServeHTTP(w, r)
	})
}
