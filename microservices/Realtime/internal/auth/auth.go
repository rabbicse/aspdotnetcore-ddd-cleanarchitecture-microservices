// Package auth verifies Chabi access tokens: the same rules as the .NET APIs and the Analytics API (docs/identity.md).
// RS512 only, keys from Chabi's JWKS (cached, re-read on an unknown kid at most every 30 s), iss, aud, exp/nbf with a
// small skew, token_use "access".
package auth

import (
	"context"
	"crypto"
	"crypto/rsa"
	"crypto/sha512"
	"encoding/base64"
	"encoding/json"
	"errors"
	"fmt"
	"log/slog"
	"math/big"
	"net/http"
	"slices"
	"strings"
	"sync"
	"time"
)

// Options configure token verification.
type Options struct {
	Authority string // JWKS = {Authority}/.well-known/jwks.json
	Issuer    string
	Audiences []string
	ClockSkew time.Duration
	Client    *http.Client     // default: 5 s timeout
	Now       func() time.Time // default: time.Now
}

// Authenticator verifies bearer tokens issued by Chabi.
type Authenticator struct {
	opts Options
	log  *slog.Logger

	mu        sync.Mutex
	keys      map[string]*rsa.PublicKey
	fetchedAt time.Time
}

// minRefetch limits JWKS reads triggered by unknown key ids.
const minRefetch = 30 * time.Second

// New returns a verifier; it reads the JWKS lazily, on the first token.
func New(opts Options, log *slog.Logger) *Authenticator {
	if opts.Client == nil {
		opts.Client = &http.Client{Timeout: 5 * time.Second}
	}
	if opts.Now == nil {
		opts.Now = time.Now
	}
	if opts.Issuer == "" {
		opts.Issuer = opts.Authority
	}
	return &Authenticator{opts: opts, log: log, keys: map[string]*rsa.PublicKey{}}
}

// Claims are the claims Realtime reads.
type Claims struct {
	Issuer      string   `json:"iss"`
	Subject     string   `json:"sub"`
	Audience    audience `json:"aud"`
	Expires     *float64 `json:"exp"`
	NotBefore   *float64 `json:"nbf"`
	TokenUse    string   `json:"token_use"`
	Permissions []string `json:"permissions"`
}

// audience is "aud" as a string or an array of strings.
type audience []string

func (a *audience) UnmarshalJSON(b []byte) error {
	var one string
	if err := json.Unmarshal(b, &one); err == nil {
		*a = audience{one}
		return nil
	}
	var many []string
	if err := json.Unmarshal(b, &many); err != nil {
		return errors.New("aud is neither a string nor an array of strings")
	}
	*a = many
	return nil
}

// Verify checks the token and returns its claims.
func (a *Authenticator) Verify(ctx context.Context, token string) (Claims, error) {
	parts := strings.Split(token, ".")
	if len(parts) != 3 {
		return Claims{}, errors.New("not a JWS compact token")
	}

	var header struct {
		Alg string `json:"alg"`
		Kid string `json:"kid"`
	}
	if err := decodeSegment(parts[0], &header); err != nil {
		return Claims{}, fmt.Errorf("header: %w", err)
	}
	if header.Alg != "RS512" {
		return Claims{}, fmt.Errorf("algorithm %q is not RS512", header.Alg)
	}

	key, err := a.key(ctx, header.Kid)
	if err != nil {
		return Claims{}, err
	}
	signature, err := base64.RawURLEncoding.DecodeString(parts[2])
	if err != nil {
		return Claims{}, errors.New("signature is not base64url")
	}
	digest := sha512.Sum512([]byte(parts[0] + "." + parts[1]))
	if err := rsa.VerifyPKCS1v15(key, crypto.SHA512, digest[:], signature); err != nil {
		return Claims{}, errors.New("bad signature")
	}

	var c Claims
	if err := decodeSegment(parts[1], &c); err != nil {
		return Claims{}, fmt.Errorf("claims: %w", err)
	}
	now := a.opts.Now()
	skew := a.opts.ClockSkew
	switch {
	case c.Issuer != a.opts.Issuer:
		return Claims{}, fmt.Errorf("issuer %q is not trusted", c.Issuer)
	case !slices.ContainsFunc(c.Audience, func(aud string) bool { return slices.Contains(a.opts.Audiences, aud) }):
		return Claims{}, errors.New("no accepted audience")
	case c.Expires == nil || now.After(unix(*c.Expires).Add(skew)):
		return Claims{}, errors.New("expired")
	case c.NotBefore != nil && now.Add(skew).Before(unix(*c.NotBefore)):
		return Claims{}, errors.New("not valid yet")
	case c.TokenUse != "access":
		return Claims{}, fmt.Errorf("token_use %q is not access", c.TokenUse)
	}
	return c, nil
}

func unix(seconds float64) time.Time {
	return time.Unix(0, int64(seconds*float64(time.Second)))
}

func decodeSegment(segment string, v any) error {
	raw, err := base64.RawURLEncoding.DecodeString(segment)
	if err != nil {
		return errors.New("not base64url")
	}
	return json.Unmarshal(raw, v)
}

// key returns the public key for kid, reading the JWKS when it is unknown (at most every minRefetch).
func (a *Authenticator) key(ctx context.Context, kid string) (*rsa.PublicKey, error) {
	a.mu.Lock()
	defer a.mu.Unlock()

	if k, ok := a.keys[kid]; ok {
		return k, nil
	}
	if !a.fetchedAt.IsZero() && a.opts.Now().Sub(a.fetchedAt) < minRefetch {
		return nil, fmt.Errorf("unknown key id %q", kid)
	}

	keys, err := a.fetch(ctx)
	a.fetchedAt = a.opts.Now()
	if err != nil {
		return nil, err
	}
	a.keys = keys
	if k, ok := keys[kid]; ok {
		return k, nil
	}
	return nil, fmt.Errorf("unknown key id %q", kid)
}

func (a *Authenticator) fetch(ctx context.Context) (map[string]*rsa.PublicKey, error) {
	req, err := http.NewRequestWithContext(ctx, http.MethodGet, a.opts.Authority+"/.well-known/jwks.json", nil)
	if err != nil {
		return nil, err
	}
	resp, err := a.opts.Client.Do(req)
	if err != nil {
		return nil, fmt.Errorf("read jwks: %w", err)
	}
	defer func() { _ = resp.Body.Close() }()
	if resp.StatusCode != http.StatusOK {
		return nil, fmt.Errorf("read jwks: status %d", resp.StatusCode)
	}

	var set struct {
		Keys []struct {
			Kty string `json:"kty"`
			Kid string `json:"kid"`
			Use string `json:"use"`
			N   string `json:"n"`
			E   string `json:"e"`
		} `json:"keys"`
	}
	if err := json.NewDecoder(resp.Body).Decode(&set); err != nil {
		return nil, fmt.Errorf("read jwks: %w", err)
	}

	keys := map[string]*rsa.PublicKey{}
	for _, k := range set.Keys {
		if k.Kty != "RSA" || (k.Use != "" && k.Use != "sig") {
			continue
		}
		n, errN := base64.RawURLEncoding.DecodeString(k.N)
		e, errE := base64.RawURLEncoding.DecodeString(k.E)
		if errN != nil || errE != nil || len(e) == 0 || len(e) > 4 {
			continue
		}
		keys[k.Kid] = &rsa.PublicKey{N: new(big.Int).SetBytes(n), E: int(new(big.Int).SetBytes(e).Int64())}
	}
	return keys, nil
}

// ExpiresAt is when the token stops being valid (exp plus the clock skew). A connection opened with the token is
// closed then, and the client reconnects with a fresh one.
func (a *Authenticator) ExpiresAt(c Claims) time.Time {
	if c.Expires == nil {
		return a.opts.Now()
	}
	return unix(*c.Expires).Add(a.opts.ClockSkew)
}

// Subprotocol is the WebSocket subprotocol clients offer; the server always selects it.
const Subprotocol = "realtime.v1"

// TokenProtocolPrefix marks the subprotocol that carries the token: browsers cannot set headers on a WebSocket, so a
// browser offers ["realtime.v1", "access_token.<jwt>"] (a JWT is base64url and dots, valid in a subprotocol).
const TokenProtocolPrefix = "access_token."

// TokenFrom finds the access token of a WebSocket handshake, in this order: the Authorization header (Bearer), a
// subprotocol "access_token.<jwt>", the query parameter access_token. The query is the last resort: URLs end up in
// logs (Realtime never logs them, proxies may).
func TokenFrom(r *http.Request) string {
	if token, ok := strings.CutPrefix(r.Header.Get("Authorization"), "Bearer "); ok && strings.TrimSpace(token) != "" {
		return strings.TrimSpace(token)
	}
	for _, header := range r.Header.Values("Sec-WebSocket-Protocol") {
		for _, p := range strings.Split(header, ",") {
			if token, ok := strings.CutPrefix(strings.TrimSpace(p), TokenProtocolPrefix); ok && token != "" {
				return token
			}
		}
	}
	return strings.TrimSpace(r.URL.Query().Get("access_token"))
}
