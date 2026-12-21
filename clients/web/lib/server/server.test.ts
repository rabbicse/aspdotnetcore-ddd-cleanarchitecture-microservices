import { afterEach, describe, expect, it, vi } from "vitest";
import { errorCode, readTokens } from "./chabi";
import { authMode, gatewayUrl, upstreamUrl } from "./config";
import { expiresSoon, readClaims } from "./jwt";
import { buildUpstreamUrl, clientAddress, pickRequestHeaders, pickResponseHeaders, rewriteLocation } from "./proxy";

afterEach(() => vi.unstubAllEnvs());

describe("proxy helpers", () => {
  it("joins base, encoded segments and query", () => {
    expect(buildUpstreamUrl("http://api:8080", ["api", "customers"], "?page=1")).toBe("http://api:8080/api/customers?page=1");
    expect(buildUpstreamUrl("http://api:8080", ["api", "a b"], "")).toBe("http://api:8080/api/a%20b");
  });

  it("refuses dot segments", () => {
    expect(buildUpstreamUrl("http://api:8080", ["..", "admin"], "")).toBeNull();
    expect(buildUpstreamUrl("http://api:8080", ["api", "."], "")).toBeNull();
  });

  it("forwards only allowed request headers and adds the bearer token", () => {
    const source = new Headers({ "Content-Type": "application/json", "Idempotency-Key": "k1", Cookie: "wallet_at=secret", Host: "x" });
    const headers = pickRequestHeaders(source, "token-1");
    expect(headers.get("idempotency-key")).toBe("k1");
    expect(headers.get("content-type")).toBe("application/json");
    expect(headers.get("authorization")).toBe("Bearer token-1");
    expect(headers.get("cookie")).toBeNull();
    expect(headers.get("host")).toBeNull();
  });

  it("sends the browser's address as X-Forwarded-For, so the gateway limits each user on their own", () => {
    // Next.js fills X-Forwarded-For with the socket's peer when the request has none.
    const headers = pickRequestHeaders(new Headers({ "X-Forwarded-For": "198.51.100.7" }), null, 0);
    expect(headers.get("x-forwarded-for")).toBe("198.51.100.7");
    expect(pickRequestHeaders(new Headers(), null, 0).get("x-forwarded-for")).toBeNull();
  });

  it("takes the client address the trusted proxies appended, never one the client wrote", () => {
    const chain = new Headers({ "X-Forwarded-For": "10.6.6.6, 203.0.113.4, 172.18.0.9" });
    expect(clientAddress(chain, 0)).toBe("172.18.0.9");
    expect(clientAddress(chain, 1)).toBe("203.0.113.4");
    expect(clientAddress(new Headers({ "X-Forwarded-For": "203.0.113.4" }), 1)).toBeNull();
    expect(clientAddress(new Headers({ "X-Forwarded-For": "::ffff:172.18.0.1" }), 0)).toBe("::ffff:172.18.0.1");
    expect(clientAddress(new Headers({ "X-Forwarded-For": "evil.example, <script>" }), 0)).toBeNull();
  });

  it("passes the read-your-writes token both ways", () => {
    expect(pickRequestHeaders(new Headers({ "X-Read-After": "w-9" }), null, 0).get("x-read-after")).toBe("w-9");
    expect(pickResponseHeaders(new Headers({ "X-Read-After": "w-10" })).get("x-read-after")).toBe("w-10");
  });

  it("never lets the browser choose the Authorization header", () => {
    expect(pickRequestHeaders(new Headers({ Authorization: "Bearer forged" }), null).get("authorization")).toBeNull();
  });

  it("passes Idempotency-Replayed back and drops the rest", () => {
    const headers = pickResponseHeaders(new Headers({ "Idempotency-Replayed": "true", "Set-Cookie": "a=b", Server: "Kestrel" }));
    expect(headers.get("idempotency-replayed")).toBe("true");
    expect(headers.get("set-cookie")).toBeNull();
    expect(headers.get("server")).toBeNull();
  });

  it("passes the gateway's correlation id back", () => {
    expect(pickResponseHeaders(new Headers({ "X-Correlation-Id": "c-1" })).get("x-correlation-id")).toBe("c-1");
  });

  it("points a Location from the gateway back at this app's proxy", () => {
    const headers = pickResponseHeaders(new Headers({ Location: "/wallet/api/transfers/9" }), {
      base: "http://gateway:8080/wallet",
      service: "wallet",
    });
    expect(headers.get("location")).toBe("/backend/wallet/api/transfers/9");
  });

  it("rewrites Locations on the upstream base only", () => {
    const gateway = "http://gateway:8080/kyc";
    expect(rewriteLocation("/kyc/api/customers/7?x=1", gateway, "kyc")).toBe("/backend/kyc/api/customers/7?x=1");
    expect(rewriteLocation("http://gateway:8080/kyc/api/customers/7", gateway, "kyc")).toBe("/backend/kyc/api/customers/7");
    // Another route of the gateway, another host (presigned storage), a relative reference: unchanged.
    expect(rewriteLocation("/wallet/api/wallets/1", gateway, "kyc")).toBe("/wallet/api/wallets/1");
    expect(rewriteLocation("/kycx/api", gateway, "kyc")).toBe("/kycx/api");
    expect(rewriteLocation("http://minio:9000/kyc-documents/1", gateway, "kyc")).toBe("http://minio:9000/kyc-documents/1");
    expect(rewriteLocation("//evil.example/x", gateway, "kyc")).toBe("//evil.example/x");
    expect(rewriteLocation("api/customers/7", gateway, "kyc")).toBe("api/customers/7");
    // A service reached directly (KYC_API_URL) answers with its own paths.
    expect(rewriteLocation("/api/customers/7", "http://api:8080", "kyc")).toBe("/backend/kyc/api/customers/7");
    expect(rewriteLocation("http://api:8080/api/customers/7", "http://api:8080/", "kyc")).toBe("/backend/kyc/api/customers/7");
  });
});

describe("config", () => {
  it("defaults to no auth and the gateway on its host port", () => {
    vi.stubEnv("AUTH_MODE", "");
    vi.stubEnv("NEXT_PUBLIC_AUTH_MODE", "");
    vi.stubEnv("GATEWAY_URL", "");
    vi.stubEnv("KYC_API_URL", "");
    vi.stubEnv("WALLET_API_URL", "");
    vi.stubEnv("SANDBOX_URL", "");
    expect(authMode()).toBe("none");
    expect(gatewayUrl()).toBe("http://localhost:18090");
    expect(upstreamUrl("kyc")).toBe("http://localhost:18090/kyc");
    expect(upstreamUrl("wallet")).toBe("http://localhost:18090/wallet");
    expect(upstreamUrl("sandbox")).toBe("http://localhost:18099");
  });

  it("sends KYC and Wallet through the gateway's route prefixes", () => {
    vi.stubEnv("GATEWAY_URL", "http://gateway:8080/");
    vi.stubEnv("KYC_API_URL", "");
    vi.stubEnv("WALLET_API_URL", " ");
    expect(upstreamUrl("kyc")).toBe("http://gateway:8080/kyc");
    expect(upstreamUrl("wallet")).toBe("http://gateway:8080/wallet");
    expect(buildUpstreamUrl(upstreamUrl("wallet"), ["api", "wallets", "me"], "")).toBe("http://gateway:8080/wallet/api/wallets/me");
  });

  it("reads the environment at run time; a service URL bypasses the gateway", () => {
    vi.stubEnv("AUTH_MODE", "Chabi");
    vi.stubEnv("GATEWAY_URL", "http://gateway:8080");
    vi.stubEnv("KYC_API_URL", "http://api:8080/");
    expect(authMode()).toBe("chabi");
    expect(upstreamUrl("kyc")).toBe("http://api:8080");
    expect(upstreamUrl("wallet")).toBe("http://gateway:8080/wallet");
  });
});

describe("jwt", () => {
  const token = (claims: object) => `h.${Buffer.from(JSON.stringify(claims)).toString("base64url")}.s`;

  it("reads subject, expiry, roles and permissions", () => {
    const claims = readClaims(token({ sub: "u1", exp: 1000, roles: ["operator"], permissions: ["kyc:read"] }));
    expect(claims).toEqual({ sub: "u1", exp: 1000, sid: "", roles: ["operator"], permissions: ["kyc:read"] });
    expect(readClaims(token({ sub: "u1", exp: 1, sid: "s-1" }))?.sid).toBe("s-1");
  });

  it("returns null for anything that is not a token", () => {
    expect(readClaims("garbage")).toBeNull();
    expect(readClaims("a.b.c")).toBeNull();
    expect(readClaims(token({ exp: 1 }))).toBeNull();
  });

  it("flags a token that expires within the margin", () => {
    expect(expiresSoon({ sub: "u", exp: 100, sid: "", roles: [], permissions: [] }, 80_000)).toBe(true);
    expect(expiresSoon({ sub: "u", exp: 100, sid: "", roles: [], permissions: [] }, 60_000)).toBe(false);
  });
});

describe("chabi", () => {
  it("reads tokens at the top level or under data", () => {
    const tokens = { access_token: "a", refresh_token: "r", expires_in: 900 };
    expect(readTokens(tokens)).toEqual({ accessToken: "a", refreshToken: "r", expiresIn: 900 });
    expect(readTokens({ data: tokens })).toEqual({ accessToken: "a", refreshToken: "r", expiresIn: 900 });
    expect(() => readTokens({})).toThrow();
  });

  it("reads both error shapes", () => {
    expect(errorCode({ error: { code: "invalid_credentials" } })).toBe("invalid_credentials");
    expect(errorCode({ error: "invalid_grant" })).toBe("invalid_grant");
    expect(errorCode(null)).toBe("unexpected_response");
  });
});
