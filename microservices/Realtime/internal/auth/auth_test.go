package auth_test

import (
	"context"
	"io"
	"log/slog"
	"net/http/httptest"
	"testing"
	"time"

	"github.com/rabbicse/aspdotnetcore-ddd-cleanarchitecture-microservices/microservices/Realtime/internal/auth"
	"github.com/rabbicse/aspdotnetcore-ddd-cleanarchitecture-microservices/microservices/Realtime/internal/auth/authtest"
)

func authenticator(issuer *authtest.Issuer) *auth.Authenticator {
	return auth.New(auth.Options{Authority: issuer.URL, Audiences: []string{authtest.Audience}, ClockSkew: 5 * time.Second},
		slog.New(slog.NewTextHandler(io.Discard, nil)))
}

func TestVerifyAcceptsAChabiAccessToken(t *testing.T) {
	issuer := authtest.New(t)
	claims, err := authenticator(issuer).Verify(context.Background(), issuer.Token(t, issuer.Claims("user-1", "realtime:read")))
	if err != nil {
		t.Fatal(err)
	}
	if claims.Subject != "user-1" || len(claims.Permissions) != 1 || claims.Permissions[0] != "realtime:read" {
		t.Fatalf("claims = %+v", claims)
	}
}

func TestVerifyRefusesBadTokens(t *testing.T) {
	issuer := authtest.New(t)
	a := authenticator(issuer)
	with := func(change func(map[string]any)) string {
		c := issuer.Claims("user-1")
		change(c)
		return issuer.Token(t, c)
	}
	cases := map[string]string{
		"garbage":        "not-a-token",
		"wrong alg":      issuer.TokenWithHeader(t, map[string]any{"alg": "RS256", "kid": authtest.Kid}, issuer.Claims("u")),
		"unknown kid":    issuer.TokenWithHeader(t, map[string]any{"alg": "RS512", "kid": "other"}, issuer.Claims("u")),
		"expired":        with(func(c map[string]any) { c["exp"] = time.Now().Add(-time.Minute).Unix() }),
		"wrong audience": with(func(c map[string]any) { c["aud"] = "someone-else" }),
		"wrong issuer":   with(func(c map[string]any) { c["iss"] = "http://evil" }),
		"id token":       with(func(c map[string]any) { c["token_use"] = "id" }),
	}
	for name, token := range cases {
		if _, err := a.Verify(context.Background(), token); err == nil {
			t.Errorf("%s: accepted", name)
		}
	}
	tampered := issuer.Token(t, issuer.Claims("user-1"))
	tampered = tampered[:len(tampered)-4] + "AAAA"
	if _, err := a.Verify(context.Background(), tampered); err == nil {
		t.Error("tampered signature accepted")
	}
}

func TestExpiresAtIsExpPlusSkew(t *testing.T) {
	issuer := authtest.New(t)
	a := authenticator(issuer)
	exp := time.Now().Add(time.Minute).Truncate(time.Second)
	c := issuer.Claims("u")
	c["exp"] = exp.Unix()
	claims, err := a.Verify(context.Background(), issuer.Token(t, c))
	if err != nil {
		t.Fatal(err)
	}
	if got := a.ExpiresAt(claims); !got.Equal(exp.Add(5 * time.Second)) {
		t.Fatalf("ExpiresAt = %v, want %v", got, exp.Add(5*time.Second))
	}
}

func TestTokenFromHeaderSubprotocolOrQuery(t *testing.T) {
	r := httptest.NewRequest("GET", "/ws?access_token=from-query", nil)
	if got := auth.TokenFrom(r); got != "from-query" {
		t.Fatalf("query: %q", got)
	}
	r.Header.Set("Sec-WebSocket-Protocol", "realtime.v1, access_token.from-protocol")
	if got := auth.TokenFrom(r); got != "from-protocol" {
		t.Fatalf("subprotocol: %q", got)
	}
	r.Header.Set("Authorization", "Bearer from-header")
	if got := auth.TokenFrom(r); got != "from-header" {
		t.Fatalf("header: %q", got)
	}
	if got := auth.TokenFrom(httptest.NewRequest("GET", "/ws", nil)); got != "" {
		t.Fatalf("none: %q", got)
	}
}
