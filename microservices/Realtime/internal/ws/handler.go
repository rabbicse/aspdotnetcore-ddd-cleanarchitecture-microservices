// Package ws serves GET /ws: it authenticates the handshake, registers the connection with the hub and writes its
// notifications, with ping/pong keepalive and bounded buffers.
package ws

import (
	"context"
	"encoding/json"
	"errors"
	"log/slog"
	"net/http"
	"slices"
	"strings"
	"time"

	"github.com/coder/websocket"

	"github.com/rabbicse/aspdotnetcore-ddd-cleanarchitecture-microservices/microservices/Realtime/internal/auth"
	"github.com/rabbicse/aspdotnetcore-ddd-cleanarchitecture-microservices/microservices/Realtime/internal/push"
)

// Permission lets an operator subscribe to every user's notifications.
const Permission = "realtime:read"

// maxFilters caps customerId/walletId query parameters per connection.
const maxFilters = 20

// Verifier checks access tokens; *auth.Authenticator is one.
type Verifier interface {
	Verify(ctx context.Context, token string) (auth.Claims, error)
	ExpiresAt(c auth.Claims) time.Time
}

// Options configure the handler.
type Options struct {
	// Verifier checks tokens; nil means auth is off (development): no token, filters by customerId/walletId.
	Verifier Verifier
	// OriginPatterns are the browser origins accepted besides the request's own host (host patterns such as
	// "localhost:13080" or "*.example.com"). Requests without an Origin header (mobile, curl) are not browsers and pass.
	OriginPatterns []string
	PingInterval   time.Duration
	WriteTimeout   time.Duration
}

// Handler is the /ws endpoint.
type Handler struct {
	hub  *push.Hub
	opts Options
	log  *slog.Logger
}

// NewHandler returns the endpoint.
func NewHandler(hub *push.Hub, opts Options, log *slog.Logger) *Handler {
	if opts.PingInterval <= 0 {
		opts.PingInterval = 25 * time.Second
	}
	if opts.WriteTimeout <= 0 {
		opts.WriteTimeout = 10 * time.Second
	}
	return &Handler{hub: hub, opts: opts, log: log}
}

// subscription is what a handshake resolves to.
type subscription struct {
	principal string
	keys      []string
	scope     string    // "owner", "all" or "filtered"
	expires   time.Time // zero: never (auth off)
}

// Hello is the first message on every connection. Clients treat it as "(re)connected": re-read the state, since
// notifications sent while disconnected are not replayed.
type Hello struct {
	Type  string `json:"type"`  // "hello"
	Scope string `json:"scope"` // "owner": the signed-in user's own events; "all"; "filtered" (by customerId/walletId)
}

func (h *Handler) ServeHTTP(w http.ResponseWriter, r *http.Request) {
	sub, status, detail := h.authorize(r)
	if status != 0 {
		if status == http.StatusUnauthorized {
			w.Header().Set("WWW-Authenticate", "Bearer")
		}
		http.Error(w, detail, status)
		return
	}

	client, err := h.hub.Register(sub.principal, sub.keys)
	if err != nil {
		code := http.StatusServiceUnavailable
		if errors.Is(err, push.ErrTooManyForOwner) {
			code = http.StatusTooManyRequests
		}
		w.Header().Set("Retry-After", "5")
		http.Error(w, err.Error(), code)
		return
	}
	defer h.hub.Unregister(client)

	conn, err := websocket.Accept(w, r, &websocket.AcceptOptions{
		Subprotocols:   []string{auth.Subprotocol},
		OriginPatterns: h.opts.OriginPatterns,
	})
	if err != nil {
		h.log.Debug("websocket handshake refused", "error", err)
		return // Accept has written the response
	}
	defer func() { _ = conn.CloseNow() }()
	conn.SetReadLimit(1024) // clients send nothing but control frames

	h.serve(r.Context(), conn, client, sub)
}

func (h *Handler) serve(ctx context.Context, conn *websocket.Conn, client *push.Client, sub subscription) {
	// Clients only listen. CloseRead reads (and answers) control frames, and closes the connection if a data message
	// arrives; its context ends when the connection does.
	ctx = conn.CloseRead(ctx)

	hello, _ := json.Marshal(Hello{Type: "hello", Scope: sub.scope})
	if err := h.write(ctx, conn, hello); err != nil {
		return
	}

	ping := time.NewTicker(h.opts.PingInterval)
	defer ping.Stop()
	var expired <-chan time.Time
	if !sub.expires.IsZero() {
		timer := time.NewTimer(time.Until(sub.expires))
		defer timer.Stop()
		expired = timer.C
	}

	for {
		select {
		case <-ctx.Done():
			return
		case <-client.Done():
			code, reason := client.Reason()
			_ = conn.Close(websocket.StatusCode(code), reason)
			return
		case <-expired:
			_ = conn.Close(websocket.StatusPolicyViolation, "token expired")
			return
		case body := <-client.Send():
			if err := h.write(ctx, conn, body); err != nil {
				return
			}
		case <-ping.C:
			pctx, cancel := context.WithTimeout(ctx, h.opts.WriteTimeout)
			err := conn.Ping(pctx)
			cancel()
			if err != nil {
				h.log.Debug("ping failed; closing", "error", err)
				return
			}
		}
	}
}

func (h *Handler) write(ctx context.Context, conn *websocket.Conn, body []byte) error {
	wctx, cancel := context.WithTimeout(ctx, h.opts.WriteTimeout)
	defer cancel()
	return conn.Write(wctx, websocket.MessageText, body)
}

// authorize resolves the handshake to a subscription, or to an HTTP status and message.
func (h *Handler) authorize(r *http.Request) (subscription, int, string) {
	customers, wallets, err := filters(r)
	if err != nil {
		return subscription{}, http.StatusBadRequest, err.Error()
	}
	filtered := make([]string, 0, len(customers)+len(wallets))
	for _, c := range customers {
		filtered = append(filtered, push.CustomerKey(c))
	}
	for _, w := range wallets {
		filtered = append(filtered, push.WalletKey(w))
	}

	if h.opts.Verifier == nil {
		// Auth off (development, like the other APIs): anyone may listen, to everything or to the ids they name.
		// No principal, so no per-user limit (behind a gateway every client has the gateway's address).
		sub := subscription{keys: []string{push.KeyAll}, scope: "all"}
		if len(filtered) > 0 {
			sub.keys, sub.scope = filtered, "filtered"
		}
		return sub, 0, ""
	}

	token := auth.TokenFrom(r)
	if token == "" {
		return subscription{}, http.StatusUnauthorized, "An access token is required."
	}
	claims, err := h.opts.Verifier.Verify(r.Context(), token)
	if err != nil || claims.Subject == "" {
		h.log.Info("token rejected", "error", err)
		return subscription{}, http.StatusUnauthorized, "The token is not valid."
	}

	sub := subscription{principal: "sub:" + claims.Subject, expires: h.opts.Verifier.ExpiresAt(claims)}
	switch {
	case slices.Contains(claims.Permissions, Permission) && len(filtered) > 0:
		sub.keys, sub.scope = filtered, "filtered"
	case slices.Contains(claims.Permissions, Permission):
		sub.keys, sub.scope = []string{push.KeyAll}, "all"
	case len(filtered) > 0:
		return subscription{}, http.StatusForbidden, "Filters by customerId or walletId need the " + Permission + " permission."
	default:
		// A customer: their own events, found through the customer -> owner index.
		sub.keys, sub.scope = []string{push.OwnerKey(claims.Subject)}, "owner"
	}
	return sub, 0, ""
}

func filters(r *http.Request) (customers, wallets []string, err error) {
	q := r.URL.Query()
	read := func(name string) ([]string, error) {
		var out []string
		for _, v := range q[name] {
			for _, id := range strings.Split(v, ",") {
				id = strings.TrimSpace(id)
				if id == "" {
					continue
				}
				if !push.IsUUID(id) {
					return nil, errors.New(name + " must be a UUID")
				}
				out = append(out, strings.ToLower(id))
			}
		}
		return out, nil
	}
	if customers, err = read("customerId"); err != nil {
		return nil, nil, err
	}
	if wallets, err = read("walletId"); err != nil {
		return nil, nil, err
	}
	if len(customers)+len(wallets) > maxFilters {
		return nil, nil, errors.New("too many customerId/walletId filters")
	}
	return customers, wallets, nil
}
