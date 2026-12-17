package ws_test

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

	"github.com/coder/websocket"

	"github.com/rabbicse/aspdotnetcore-ddd-cleanarchitecture-microservices/microservices/Realtime/internal/auth"
	"github.com/rabbicse/aspdotnetcore-ddd-cleanarchitecture-microservices/microservices/Realtime/internal/auth/authtest"
	"github.com/rabbicse/aspdotnetcore-ddd-cleanarchitecture-microservices/microservices/Realtime/internal/push"
	"github.com/rabbicse/aspdotnetcore-ddd-cleanarchitecture-microservices/microservices/Realtime/internal/ws"
)

const (
	customer = "6b1d5c1e-8a51-4c43-9d34-3a8f0f1b2c3d"
	wallet   = "1a2b3c4d-0000-4000-8000-00000000000a"
)

var quiet = slog.New(slog.NewTextHandler(io.Discard, nil))

func server(t *testing.T, hub *push.Hub, opts ws.Options) string {
	t.Helper()
	mux := http.NewServeMux()
	mux.Handle("GET /ws", ws.NewHandler(hub, opts, quiet))
	s := httptest.NewServer(mux)
	t.Cleanup(func() { hub.Shutdown(); s.Close() })
	return "ws" + strings.TrimPrefix(s.URL, "http") + "/ws"
}

func dial(t *testing.T, url string, opts *websocket.DialOptions) (*websocket.Conn, *http.Response, error) {
	t.Helper()
	ctx, cancel := context.WithTimeout(context.Background(), 5*time.Second)
	defer cancel()
	if opts == nil {
		opts = &websocket.DialOptions{}
	}
	if opts.Subprotocols == nil {
		opts.Subprotocols = []string{auth.Subprotocol}
	}
	c, resp, err := websocket.Dial(ctx, url, opts)
	if c != nil {
		t.Cleanup(func() { _ = c.CloseNow() })
	}
	return c, resp, err
}

func read(t *testing.T, c *websocket.Conn) map[string]string {
	t.Helper()
	ctx, cancel := context.WithTimeout(context.Background(), 5*time.Second)
	defer cancel()
	_, body, err := c.Read(ctx)
	if err != nil {
		t.Fatalf("read: %v", err)
	}
	var m map[string]string
	if err := json.Unmarshal(body, &m); err != nil {
		t.Fatal(err)
	}
	return m
}

// waitFor polls until the hub has n connections (registration happens before the handshake completes, but be safe).
func waitFor(t *testing.T, hub *push.Hub, n int) {
	t.Helper()
	for range 200 {
		if hub.Connections() == n {
			return
		}
		time.Sleep(10 * time.Millisecond)
	}
	t.Fatalf("connections = %d, want %d", hub.Connections(), n)
}

func TestAuthOffFiltersByWalletAndCustomer(t *testing.T) {
	hub := push.NewHub(push.Limits{})
	url := server(t, hub, ws.Options{})

	c, _, err := dial(t, url+"?walletId="+strings.ToUpper(wallet), nil)
	if err != nil {
		t.Fatal(err)
	}
	if c.Subprotocol() != auth.Subprotocol {
		t.Fatalf("subprotocol %q", c.Subprotocol())
	}
	if hello := read(t, c); hello["type"] != "hello" || hello["scope"] != "filtered" {
		t.Fatalf("hello = %v", hello)
	}
	waitFor(t, hub, 1)

	hub.Publish(push.Notification{Type: "other"}, []string{push.KeyAll, push.WalletKey("1a2b3c4d-0000-4000-8000-00000000000b")})
	hub.Publish(push.Notification{Type: "wallet.topped-up", WalletID: wallet}, []string{push.KeyAll, push.WalletKey(wallet)})
	if n := read(t, c); n["type"] != "wallet.topped-up" || n["walletId"] != wallet {
		t.Fatalf("notification = %v", n)
	}

	if _, resp, err := dial(t, url+"?customerId=not-a-uuid", nil); err == nil || resp.StatusCode != http.StatusBadRequest {
		t.Fatalf("bad filter: %v %v", err, resp)
	}
}

func TestOriginCheck(t *testing.T) {
	hub := push.NewHub(push.Limits{})
	url := server(t, hub, ws.Options{OriginPatterns: []string{"localhost:13080"}})

	_, resp, err := dial(t, url, &websocket.DialOptions{HTTPHeader: http.Header{"Origin": {"http://evil.example"}}})
	if err == nil || resp.StatusCode != http.StatusForbidden {
		t.Fatalf("foreign origin: %v %v", err, resp)
	}
	if _, _, err := dial(t, url, &websocket.DialOptions{HTTPHeader: http.Header{"Origin": {"http://localhost:13080"}}}); err != nil {
		t.Fatalf("allowed origin: %v", err)
	}
	if _, _, err := dial(t, url, nil); err != nil {
		t.Fatalf("no origin (not a browser): %v", err)
	}
}

func TestAuthOnCustomerGetsOnlyTheirOwnEvents(t *testing.T) {
	issuer := authtest.New(t)
	verifier := auth.New(auth.Options{Authority: issuer.URL, Audiences: []string{authtest.Audience}}, quiet)
	hub := push.NewHub(push.Limits{MaxConnectionsPerOwner: 1})
	url := server(t, hub, ws.Options{Verifier: verifier})

	if _, resp, err := dial(t, url, nil); err == nil || resp.StatusCode != http.StatusUnauthorized {
		t.Fatalf("no token: %v %v", err, resp)
	}
	if _, resp, err := dial(t, url+"?access_token=garbage", nil); err == nil || resp.StatusCode != http.StatusUnauthorized {
		t.Fatalf("bad token: %v %v", err, resp)
	}

	token := issuer.Token(t, issuer.Claims("user-a"))
	if _, resp, err := dial(t, url+"?walletId="+wallet+"&access_token="+token, nil); err == nil || resp.StatusCode != http.StatusForbidden {
		t.Fatalf("customer with a filter: %v %v", err, resp)
	}

	// The browser way: the token rides in a subprotocol; the server selects realtime.v1.
	c, _, err := dial(t, url, &websocket.DialOptions{Subprotocols: []string{auth.Subprotocol, auth.TokenProtocolPrefix + token}})
	if err != nil {
		t.Fatal(err)
	}
	if c.Subprotocol() != auth.Subprotocol {
		t.Fatalf("subprotocol %q", c.Subprotocol())
	}
	if hello := read(t, c); hello["scope"] != "owner" {
		t.Fatalf("hello = %v", hello)
	}
	waitFor(t, hub, 1)

	// A second connection for the same user is over the per-user limit of 1.
	if _, resp, err := dial(t, url, &websocket.DialOptions{HTTPHeader: http.Header{"Authorization": {"Bearer " + token}}}); err == nil ||
		resp.StatusCode != http.StatusTooManyRequests {
		t.Fatalf("over the limit: %v %v", err, resp)
	}

	hub.Publish(push.Notification{Type: "someone-else"}, []string{push.KeyAll, push.OwnerKey("user-b")})
	hub.Publish(push.Notification{Type: "mine", CustomerID: customer}, []string{push.KeyAll, push.OwnerKey("user-a")})
	if n := read(t, c); n["type"] != "mine" {
		t.Fatalf("notification = %v", n)
	}
}

func TestAuthOnOperatorSeesEverything(t *testing.T) {
	issuer := authtest.New(t)
	verifier := auth.New(auth.Options{Authority: issuer.URL, Audiences: []string{authtest.Audience}}, quiet)
	hub := push.NewHub(push.Limits{})
	url := server(t, hub, ws.Options{Verifier: verifier})

	token := issuer.Token(t, issuer.Claims("operator-1", ws.Permission))
	c, _, err := dial(t, url, &websocket.DialOptions{HTTPHeader: http.Header{"Authorization": {"Bearer " + token}}})
	if err != nil {
		t.Fatal(err)
	}
	if hello := read(t, c); hello["scope"] != "all" {
		t.Fatalf("hello = %v", hello)
	}
	waitFor(t, hub, 1)
	hub.Publish(push.Notification{Type: "anyone"}, []string{push.KeyAll, push.OwnerKey("user-b")})
	if n := read(t, c); n["type"] != "anyone" {
		t.Fatalf("notification = %v", n)
	}
}

func TestConnectionClosesWhenTheTokenExpires(t *testing.T) {
	issuer := authtest.New(t)
	verifier := auth.New(auth.Options{Authority: issuer.URL, Audiences: []string{authtest.Audience}}, quiet)
	hub := push.NewHub(push.Limits{})
	url := server(t, hub, ws.Options{Verifier: verifier})

	claims := issuer.Claims("user-a")
	claims["exp"] = float64(time.Now().Add(1500*time.Millisecond).UnixMilli()) / 1000
	c, _, err := dial(t, url+"?access_token="+issuer.Token(t, claims), nil)
	if err != nil {
		t.Fatal(err)
	}
	read(t, c) // hello
	ctx, cancel := context.WithTimeout(context.Background(), 5*time.Second)
	defer cancel()
	_, _, err = c.Read(ctx)
	if status := websocket.CloseStatus(err); status != websocket.StatusPolicyViolation {
		t.Fatalf("close status = %v (%v)", status, err)
	}
}

func TestSlowClientIsClosedWithTryAgainLater(t *testing.T) {
	hub := push.NewHub(push.Limits{SendBuffer: 1})
	url := server(t, hub, ws.Options{})
	c, _, err := dial(t, url, nil)
	if err != nil {
		t.Fatal(err)
	}
	c.SetReadLimit(1 << 20)
	waitFor(t, hub, 1)
	// The client does not read; the server's buffer of 1 (plus whatever the socket absorbs) eventually overflows.
	big := push.Notification{Type: strings.Repeat("x", 64*1024)}
	for i := 0; i < 2000 && hub.Connections() > 0; i++ {
		hub.Publish(big, []string{push.KeyAll})
	}
	ctx, cancel := context.WithTimeout(context.Background(), 10*time.Second)
	defer cancel()
	for {
		_, _, err := c.Read(ctx)
		if err == nil {
			continue
		}
		var ce websocket.CloseError
		if !errors.As(err, &ce) || ce.Code != websocket.StatusTryAgainLater {
			t.Fatalf("err = %v", err)
		}
		return
	}
}

func TestPingKeepsTheConnectionAlive(t *testing.T) {
	hub := push.NewHub(push.Limits{})
	url := server(t, hub, ws.Options{PingInterval: 50 * time.Millisecond})
	c, _, err := dial(t, url, nil)
	if err != nil {
		t.Fatal(err)
	}
	read(t, c)
	// The client's Read answers pings; after several ping rounds the connection still delivers.
	go func() {
		time.Sleep(300 * time.Millisecond)
		hub.Publish(push.Notification{Type: "late"}, []string{push.KeyAll})
	}()
	if n := read(t, c); n["type"] != "late" {
		t.Fatalf("notification = %v", n)
	}
}
