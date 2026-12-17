// Package authtest issues Chabi-like RS512 tokens and serves their JWKS, for tests.
package authtest

import (
	"crypto"
	"crypto/rand"
	"crypto/rsa"
	"crypto/sha512"
	"encoding/base64"
	"encoding/json"
	"math/big"
	"net/http"
	"net/http/httptest"
	"testing"
	"time"
)

// Audience and Issuer are what Issuer tokens carry by default.
const (
	Audience = "app_test"
	Kid      = "test-key"
)

// Issuer signs tokens and serves the JWKS at {URL}/.well-known/jwks.json.
type Issuer struct {
	URL string
	key *rsa.PrivateKey
}

// New starts the JWKS server (closed with the test).
func New(t *testing.T) *Issuer {
	t.Helper()
	key, err := rsa.GenerateKey(rand.Reader, 2048)
	if err != nil {
		t.Fatal(err)
	}
	server := httptest.NewServer(http.HandlerFunc(func(w http.ResponseWriter, r *http.Request) {
		if r.URL.Path != "/.well-known/jwks.json" {
			http.NotFound(w, r)
			return
		}
		_ = json.NewEncoder(w).Encode(map[string]any{"keys": []map[string]string{{
			"kty": "RSA", "kid": Kid, "use": "sig", "alg": "RS512",
			"n": b64(key.N.Bytes()), "e": b64(big.NewInt(int64(key.E)).Bytes()),
		}}})
	}))
	t.Cleanup(server.Close)
	return &Issuer{URL: server.URL, key: key}
}

// Claims builds the default claims of a valid access token for sub.
func (i *Issuer) Claims(sub string, permissions ...string) map[string]any {
	return map[string]any{
		"iss": i.URL, "sub": sub, "aud": Audience, "token_use": "access",
		"exp": time.Now().Add(15 * time.Minute).Unix(), "permissions": permissions,
	}
}

// Token signs claims with RS512.
func (i *Issuer) Token(t *testing.T, claims map[string]any) string {
	t.Helper()
	return i.TokenWithHeader(t, map[string]any{"alg": "RS512", "kid": Kid, "typ": "JWT"}, claims)
}

// TokenWithHeader signs claims under an arbitrary header (to test refusals).
func (i *Issuer) TokenWithHeader(t *testing.T, header, claims map[string]any) string {
	t.Helper()
	h, _ := json.Marshal(header)
	c, _ := json.Marshal(claims)
	input := b64(h) + "." + b64(c)
	digest := sha512.Sum512([]byte(input))
	sig, err := rsa.SignPKCS1v15(rand.Reader, i.key, crypto.SHA512, digest[:])
	if err != nil {
		t.Fatal(err)
	}
	return input + "." + b64(sig)
}

func b64(b []byte) string { return base64.RawURLEncoding.EncodeToString(b) }
