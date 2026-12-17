import { afterEach, describe, expect, it, vi } from "vitest";
import { errorCode, readTokens } from "./chabi";
import { authMode, upstreamUrl } from "./config";
import { expiresSoon, readClaims } from "./jwt";
import { buildUpstreamUrl, pickRequestHeaders, pickResponseHeaders } from "./proxy";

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

  it("never lets the browser choose the Authorization header", () => {
    expect(pickRequestHeaders(new Headers({ Authorization: "Bearer forged" }), null).get("authorization")).toBeNull();
  });

  it("passes Idempotency-Replayed back and drops the rest", () => {
    const headers = pickResponseHeaders(new Headers({ "Idempotency-Replayed": "true", "Set-Cookie": "a=b", Server: "Kestrel" }));
    expect(headers.get("idempotency-replayed")).toBe("true");
    expect(headers.get("set-cookie")).toBeNull();
    expect(headers.get("server")).toBeNull();
  });
});

describe("config", () => {
  it("defaults to no auth and local ports", () => {
    vi.stubEnv("AUTH_MODE", "");
    vi.stubEnv("NEXT_PUBLIC_AUTH_MODE", "");
    vi.stubEnv("WALLET_API_URL", "");
    expect(authMode()).toBe("none");
    expect(upstreamUrl("wallet")).toBe("http://localhost:18081");
  });

  it("reads the environment at run time", () => {
    vi.stubEnv("AUTH_MODE", "Chabi");
    vi.stubEnv("KYC_API_URL", "http://api:8080/");
    expect(authMode()).toBe("chabi");
    expect(upstreamUrl("kyc")).toBe("http://api:8080");
  });
});

describe("jwt", () => {
  const token = (claims: object) => `h.${Buffer.from(JSON.stringify(claims)).toString("base64url")}.s`;

  it("reads subject, expiry, roles and permissions", () => {
    const claims = readClaims(token({ sub: "u1", exp: 1000, roles: ["operator"], permissions: ["kyc:read"] }));
    expect(claims).toEqual({ sub: "u1", exp: 1000, roles: ["operator"], permissions: ["kyc:read"] });
  });

  it("returns null for anything that is not a token", () => {
    expect(readClaims("garbage")).toBeNull();
    expect(readClaims("a.b.c")).toBeNull();
    expect(readClaims(token({ exp: 1 }))).toBeNull();
  });

  it("flags a token that expires within the margin", () => {
    expect(expiresSoon({ sub: "u", exp: 100, roles: [], permissions: [] }, 80_000)).toBe(true);
    expect(expiresSoon({ sub: "u", exp: 100, roles: [], permissions: [] }, 60_000)).toBe(false);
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
