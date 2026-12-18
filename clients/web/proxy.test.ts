import { NextRequest } from "next/server";
import { afterEach, describe, expect, it, vi } from "vitest";
import { proxy } from "./proxy";

const token = (claims: object) => `h.${Buffer.from(JSON.stringify(claims)).toString("base64url")}.s`;

function visit(path: string, cookies: Record<string, string> = {}) {
  const cookie = Object.entries(cookies)
    .map(([name, value]) => `${name}=${value}`)
    .join("; ");
  return proxy(new NextRequest(`http://web.test${path}`, { headers: cookie ? { cookie } : {} }));
}

const location = (response: Response) => response.headers.get("location");

afterEach(() => vi.unstubAllEnvs());

describe("proxy (route protection)", () => {
  it("lets everything through with AUTH_MODE=none", () => {
    vi.stubEnv("AUTH_MODE", "none");
    expect(location(visit("/wallet"))).toBeNull();
    expect(location(visit("/operator"))).toBeNull();
  });

  it("sends a visitor without a session to sign-in, back to the page afterwards", () => {
    vi.stubEnv("AUTH_MODE", "chabi");
    expect(location(visit("/wallet?tab=send"))).toBe("http://web.test/sign-in?returnTo=%2Fwallet%3Ftab%3Dsend");
    expect(location(visit("/"))).toBe("http://web.test/sign-in");
  });

  it("keeps the sign-in and recovery pages open", () => {
    vi.stubEnv("AUTH_MODE", "chabi");
    for (const path of ["/sign-in", "/forgot-password", "/reset-password?token=chp_1", "/verify-email?token=chv_1"]) {
      expect(location(visit(path)), path).toBeNull();
    }
  });

  it("lets a signed-in user through", () => {
    vi.stubEnv("AUTH_MODE", "chabi");
    expect(location(visit("/security", { wallet_rt: "chr_1" }))).toBeNull();
  });

  it("keeps /operator for users with KYC's operator permissions", () => {
    vi.stubEnv("AUTH_MODE", "chabi");
    const customer = token({ sub: "u1", exp: 1, permissions: [] });
    const operator = token({ sub: "u2", exp: 1, permissions: ["kyc:read"] });
    expect(location(visit("/operator", { wallet_rt: "chr_1", wallet_at: customer }))).toBe("http://web.test/");
    expect(location(visit("/operator", { wallet_rt: "chr_1", wallet_at: operator }))).toBeNull();
    // No readable access token yet: the page checks for itself.
    expect(location(visit("/operator", { wallet_rt: "chr_1" }))).toBeNull();
  });
});
