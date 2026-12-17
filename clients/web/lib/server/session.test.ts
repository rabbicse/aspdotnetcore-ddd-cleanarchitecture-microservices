import { afterEach, beforeEach, describe, expect, it, vi } from "vitest";

// A cookie jar standing in for next/headers' cookies().
const jar = new Map<string, string>();
vi.mock("next/headers", () => ({
  cookies: async () => ({
    get: (name: string) => (jar.has(name) ? { name, value: jar.get(name) } : undefined),
    set: (name: string, value: string) => void jar.set(name, value),
    delete: (name: string) => void jar.delete(name),
  }),
}));

const { currentSession } = await import("./session");
const { isRefusal, ChabiError } = await import("./chabi");

const token = (claims: object) => `h.${Buffer.from(JSON.stringify(claims)).toString("base64url")}.s`;
const expired = token({ sub: "u1", exp: 1 });
const fresh = () => token({ sub: "u1", exp: Math.floor(Date.now() / 1000) + 900 });

function answer(status: number, body: unknown) {
  return vi.fn(async () => new Response(JSON.stringify(body), { status, headers: { "Content-Type": "application/json" } }));
}

let refreshToken = 0;

beforeEach(() => {
  vi.stubEnv("CHABI_URL", "http://chabi.test");
  vi.stubEnv("CHABI_CLIENT_ID", "app_1");
  jar.clear();
  jar.set("wallet_at", expired);
  // A new refresh token per test: the module shares one refresh per token for a while.
  jar.set("wallet_rt", `chr_${++refreshToken}`);
});

afterEach(() => {
  vi.unstubAllEnvs();
  vi.unstubAllGlobals();
});

describe("currentSession", () => {
  it("refreshes through /api/v1/auth/refresh (JSON) and keeps the rotated refresh token", async () => {
    const access = fresh();
    const fetch = answer(200, { data: { access_token: access, refresh_token: "chr_next", expires_in: 900 }, meta: {} });
    vi.stubGlobal("fetch", fetch);
    const sent = jar.get("wallet_rt");

    const session = await currentSession(false);

    expect(session?.accessToken).toBe(access);
    expect(jar.get("wallet_at")).toBe(access);
    expect(jar.get("wallet_rt")).toBe("chr_next");
    const [url, init] = fetch.mock.calls[0] as unknown as [string, RequestInit];
    expect(url).toBe("http://chabi.test/api/v1/auth/refresh");
    expect(init.method).toBe("POST");
    expect(new Headers(init.headers).get("content-type")).toBe("application/json");
    expect(JSON.parse(init.body as string)).toEqual({ client_id: "app_1", refresh_token: sent });
  });

  it("signs out when Chabi refuses the refresh token", async () => {
    vi.stubGlobal("fetch", answer(401, { error: { code: "refresh_token_reused", message: "reused" } }));

    expect(await currentSession(false)).toBeNull();
    expect(jar.has("wallet_at")).toBe(false);
    expect(jar.has("wallet_rt")).toBe(false);
  });

  it("keeps the session when Chabi is failing or unreachable", async () => {
    vi.stubGlobal("fetch", answer(503, { error: { code: "unavailable" } }));
    expect(await currentSession(false)).toBeNull();
    expect(jar.has("wallet_rt")).toBe(true);

    vi.stubGlobal("fetch", vi.fn(async () => Promise.reject(new TypeError("fetch failed"))));
    jar.set("wallet_rt", `chr_${++refreshToken}`);
    expect(await currentSession(false)).toBeNull();
    expect(jar.has("wallet_rt")).toBe(true);
  });

  it("does not call Chabi while the access token is fresh", async () => {
    const fetch = vi.fn();
    vi.stubGlobal("fetch", fetch);
    jar.set("wallet_at", fresh());

    expect(await currentSession(false)).not.toBeNull();
    expect(fetch).not.toHaveBeenCalled();
  });
});

describe("isRefusal", () => {
  it("is true for a refused token and false for transient failures", () => {
    expect(isRefusal(new ChabiError(401, "invalid_refresh_token"))).toBe(true);
    expect(isRefusal(new ChabiError(400, "invalid_grant"))).toBe(true);
    expect(isRefusal(new ChabiError(403, "account_disabled"))).toBe(true);
    expect(isRefusal(new ChabiError(429, "rate_limited"))).toBe(false);
    expect(isRefusal(new ChabiError(502, "unreachable"))).toBe(false);
    expect(isRefusal(new ChabiError(500, "internal"))).toBe(false);
    expect(isRefusal(new Error("CHABI_CLIENT_ID is not set"))).toBe(false);
  });
});
