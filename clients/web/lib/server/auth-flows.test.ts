import { afterEach, beforeEach, describe, expect, it, vi } from "vitest";

// A cookie jar standing in for next/headers' cookies(), with the options each cookie was set with.
const jar = new Map<string, { value: string; options?: Record<string, unknown> }>();
vi.mock("next/headers", () => ({
  cookies: async () => ({
    get: (name: string) => (jar.has(name) ? { name, value: jar.get(name)!.value } : undefined),
    set: (name: string, value: string, options?: Record<string, unknown>) => void jar.set(name, { value, options }),
    delete: (name: string | { name: string }) => void jar.delete(typeof name === "string" ? name : name.name),
  }),
}));

const signIn = await import("./sign-in");
const account = await import("./account");
const chabi = await import("./chabi");

const token = (claims: object) => `h.${Buffer.from(JSON.stringify(claims)).toString("base64url")}.s`;
const fresh = () => token({ sub: "u1", sid: "s1", exp: Math.floor(Date.now() / 1000) + 900, permissions: [] });
const tokens = (extra: object = {}) => ({ data: { access_token: fresh(), refresh_token: "chr_2", expires_in: 900, ...extra } });

interface Call {
  url: string;
  method: string;
  headers: Headers;
  body: unknown;
}

/** Stubs fetch with answers in order and records every call. */
function chabiAnswers(...answers: { status: number; body?: unknown }[]) {
  const calls: Call[] = [];
  const queue = [...answers];
  vi.stubGlobal(
    "fetch",
    vi.fn(async (url: string, init: RequestInit) => {
      calls.push({
        url,
        method: init.method ?? "GET",
        headers: new Headers(init.headers),
        body: typeof init.body === "string" ? JSON.parse(init.body) : undefined,
      });
      const next = queue.shift() ?? { status: 500 };
      return new Response(next.body === undefined ? null : JSON.stringify(next.body), {
        status: next.status,
        headers: { "Content-Type": "application/json" },
      });
    }),
  );
  return calls;
}

const request = (path: string, body?: unknown, method = "POST") =>
  new Request(`http://web.test${path}`, {
    method,
    headers: { "Content-Type": "application/json", "User-Agent": "Mozilla/5.0 (Windows NT 10.0) Chrome/140.0" },
    body: body === undefined ? undefined : JSON.stringify(body),
  });

const mfaRequired = (details: Record<string, string>) => ({
  status: 401,
  body: { error: { code: "mfa_required", message: "a second step is required", details }, meta: {} },
});

beforeEach(() => {
  vi.stubEnv("AUTH_MODE", "chabi");
  vi.stubEnv("CHABI_URL", "http://chabi.test");
  vi.stubEnv("CHABI_CLIENT_ID", "app_1");
  jar.clear();
});

afterEach(() => {
  vi.unstubAllEnvs();
  vi.unstubAllGlobals();
});

describe("sign-in with MFA", () => {
  it("keeps the mfa_token in an httpOnly cookie and tells the page which second steps it can offer", async () => {
    const calls = chabiAnswers(mfaRequired({ mfa_token: "mfa-secret", expires_in: "300", webauthn: "true" }));

    const response = await signIn.signIn(request("/api/session/login", { email: "ada@example.com", password: "pw-1" }), { register: false });

    expect(response.status).toBe(200);
    const body = await response.json();
    expect(body).toEqual({ status: "mfa_required", webauthn: true });
    expect(JSON.stringify(body)).not.toContain("mfa-secret");
    expect(jar.get("wallet_mfa")?.value).toBe("mfa-secret");
    expect(jar.get("wallet_mfa")?.options).toMatchObject({ httpOnly: true, path: "/api/session", maxAge: 300 });
    expect(jar.has("wallet_at")).toBe(false);
    expect(calls[0].url).toBe("http://chabi.test/api/v1/auth/login");
    expect(calls[0].body).toEqual({ client_id: "app_1", email: "ada@example.com", password: "pw-1" });
    // Chabi names the device and the session after the browser.
    expect(calls[0].headers.get("user-agent")).toContain("Chrome/140.0");
    // A server call: no Origin, so wallet-app's allowed_origins do not apply.
    expect(calls[0].headers.get("origin")).toBeNull();
  });

  it("finishes with a code, the device token and remember_device, then drops the mfa_token", async () => {
    jar.set("wallet_mfa", { value: "mfa-secret" });
    jar.set("wallet_dt", { value: "chd_device" });
    const calls = chabiAnswers({ status: 200, body: tokens() });

    const response = await signIn.finishMfa(request("/api/session/mfa", { code: "123 456", rememberDevice: true }));

    expect(response.status).toBe(204);
    expect(calls[0].url).toBe("http://chabi.test/api/v1/auth/login/mfa");
    expect(calls[0].body).toEqual({
      client_id: "app_1",
      mfa_token: "mfa-secret",
      mfa_code: "123456",
      device_token: "chd_device",
      remember_device: true,
    });
    expect(jar.get("wallet_rt")?.value).toBe("chr_2");
    expect(jar.has("wallet_mfa")).toBe(false);
  });

  it("finishes with a security key: both WebAuthn fields, no code", async () => {
    jar.set("wallet_mfa", { value: "mfa-secret" });
    const calls = chabiAnswers({ status: 200, body: tokens() });
    const credential = { id: "AQI", rawId: "AQI", type: "public-key", response: { clientDataJSON: "e30" } };

    const response = await signIn.finishMfa(request("/api/session/mfa", { webauthnChallengeId: "ch-1", credential }));

    expect(response.status).toBe(204);
    expect(calls[0].body).toEqual({ client_id: "app_1", mfa_token: "mfa-secret", webauthn_challenge_id: "ch-1", webauthn_credential: credential });
  });

  it("keeps the mfa_token after a wrong code, and drops it once the token is no longer usable", async () => {
    jar.set("wallet_mfa", { value: "mfa-secret" });
    chabiAnswers(
      { status: 401, body: { error: { code: "invalid_mfa_code", message: "wrong" } } },
      { status: 401, body: { error: { code: "invalid_mfa_token", message: "expired" } } },
    );

    const wrong = await signIn.finishMfa(request("/api/session/mfa", { code: "000000" }));
    expect(wrong.status).toBe(401);
    expect((await wrong.json()).code).toBe("invalid_mfa_code");
    expect(jar.has("wallet_mfa")).toBe(true);

    const expired = await signIn.finishMfa(request("/api/session/mfa", { code: "111111" }));
    expect(expired.status).toBe(401);
    expect(jar.has("wallet_mfa")).toBe(false);
  });

  it("refuses the second step without an mfa_token", async () => {
    const calls = chabiAnswers();
    const response = await signIn.finishMfa(request("/api/session/mfa", { code: "123456" }));
    expect(response.status).toBe(401);
    expect(calls).toHaveLength(0);
  });

  it("asks Chabi for a security-key challenge with the mfa_token", async () => {
    jar.set("wallet_mfa", { value: "mfa-secret" });
    const calls = chabiAnswers({ status: 200, body: { data: { challenge_id: "ch-1", public_key: { challenge: "AQ" }, expires_in: 300 } } });

    const response = await signIn.startMfaWebAuthn(request("/api/session/mfa/webauthn"));

    expect(await response.json()).toEqual({ challengeId: "ch-1", publicKey: { challenge: "AQ" } });
    expect(calls[0].url).toBe("http://chabi.test/api/v1/auth/login/mfa/webauthn");
    expect(calls[0].body).toEqual({ client_id: "app_1", mfa_token: "mfa-secret" });
  });
});

describe("devices and passkeys", () => {
  it("keeps the device token of a first sign-in and sends it the next time", async () => {
    const calls = chabiAnswers({ status: 200, body: tokens({ device: { id: "d1", token: "chd_new" } }) }, { status: 200, body: tokens({ device: { id: "d1" } }) });

    await signIn.signIn(request("/api/session/login", { email: "ada@example.com", password: "pw-1" }), { register: false });
    expect(jar.get("wallet_dt")?.value).toBe("chd_new");
    expect(jar.get("wallet_dt")?.options).toMatchObject({ httpOnly: true, path: "/api/session" });

    await signIn.signIn(request("/api/session/login", { email: "ada@example.com", password: "pw-1" }), { register: false });
    expect(calls[1].body).toMatchObject({ device_token: "chd_new" });
    expect(jar.get("wallet_dt")?.value).toBe("chd_new");
  });

  it("signs in with a passkey: start with the client id only, finish with the answer", async () => {
    const calls = chabiAnswers(
      { status: 200, body: { data: { challenge_id: "pk-1", public_key: { challenge: "AQ", allowCredentials: [] }, expires_in: 300 } } },
      { status: 200, body: tokens() },
    );

    const start = await signIn.startPasskey(request("/api/session/passkey/start"));
    expect(await start.json()).toEqual({ challengeId: "pk-1", publicKey: { challenge: "AQ", allowCredentials: [] } });
    expect(calls[0].url).toBe("http://chabi.test/api/v1/auth/passkey/start");
    expect(calls[0].body).toEqual({ client_id: "app_1" });

    const finish = await signIn.finishPasskey(request("/api/session/passkey/finish", { challengeId: "pk-1", credential: { id: "AQI" } }));
    expect(finish.status).toBe(204);
    expect(calls[1].url).toBe("http://chabi.test/api/v1/auth/passkey/finish");
    expect(calls[1].body).toEqual({ client_id: "app_1", challenge_id: "pk-1", credential: { id: "AQI" } });
    expect(jar.get("wallet_rt")?.value).toBe("chr_2");
  });
});

describe("account recovery", () => {
  it("asks for a reset link (202) and resets with the token", async () => {
    const calls = chabiAnswers({ status: 202 }, { status: 204 });

    expect((await signIn.requestPasswordReset(request("/api/session/password/forgot", { email: "ada@example.com" }))).status).toBe(202);
    expect(calls[0].url).toBe("http://chabi.test/api/v1/auth/password/forgot");
    expect(calls[0].body).toEqual({ client_id: "app_1", email: "ada@example.com" });

    expect((await signIn.finishPasswordReset(request("/api/session/password/reset", { token: "chp_1", password: "new-pass-1" }))).status).toBe(204);
    expect(calls[1].url).toBe("http://chabi.test/api/v1/auth/password/reset");
    expect(calls[1].body).toEqual({ token: "chp_1", new_password: "new-pass-1" });
  });

  it("confirms an email address and re-sends the link", async () => {
    const calls = chabiAnswers({ status: 204 }, { status: 202 });
    expect((await signIn.confirmVerificationEmail(request("/api/session/email/confirm", { token: "chv_1" }))).status).toBe(204);
    expect(calls[0].body).toEqual({ token: "chv_1" });
    expect((await signIn.requestVerificationEmail(request("/api/session/email/request", { email: "ada@example.com" }))).status).toBe(202);
    expect(calls[1].url).toBe("http://chabi.test/api/v1/auth/email-verification/request");
  });

  it("explains Chabi's error codes", async () => {
    chabiAnswers({ status: 400, body: { error: { code: "invalid_verification_token", message: "expired" } } });
    const response = await signIn.finishPasswordReset(request("/api/session/password/reset", { token: "chp_old", password: "new-pass-1" }));
    expect(response.status).toBe(400);
    expect(await response.json()).toMatchObject({ code: "invalid_verification_token", detail: expect.stringContaining("expired") });
  });

  it("is off with AUTH_MODE=none", async () => {
    vi.stubEnv("AUTH_MODE", "none");
    const calls = chabiAnswers();
    expect((await signIn.requestPasswordReset(request("/api/session/password/forgot", { email: "a@b.c" }))).status).toBe(404);
    expect((await account.handleAccount(request("/api/account/mfa", undefined, "GET"), ["mfa"])).status).toBe(404);
    expect(calls).toHaveLength(0);
  });
});

describe("account routes", () => {
  it("allows only the listed routes and ids", () => {
    expect(account.matchAccountRoute("GET", ["mfa"])?.chabiPath).toBe("/api/v1/users/me/mfa");
    expect(account.matchAccountRoute("POST", ["passkeys", "pk_1-a", "remove"])?.chabiPath).toBe("/api/v1/users/me/passkeys/pk_1-a/remove");
    expect(account.matchAccountRoute("DELETE", ["sessions", "8d1c"])?.chabiPath).toBe("/api/v1/users/me/sessions/8d1c");
    expect(account.matchAccountRoute("GET", ["sessions"])?.chabiPath).toBe("/api/v1/users/me/sessions?limit=50");
    expect(account.matchAccountRoute("DELETE", ["mfa"])).toBeNull();
    expect(account.matchAccountRoute("POST", ["passkeys", "..", "remove"])).toBeNull();
    expect(account.matchAccountRoute("POST", ["passkeys", "a%2Fb", "remove"])).toBeNull();
    expect(account.matchAccountRoute("GET", ["roles"])).toBeNull();
  });

  it("passes only the route's fields", () => {
    expect(account.pickFields({ password: "pw", mfa_code: "1", admin: true, extra: "x" }, ["password", "mfa_code"])).toEqual({ password: "pw", mfa_code: "1" });
    expect(account.pickFields({ credential: { id: "a" }, name: 7 }, ["credential", "name"])).toEqual({ credential: { id: "a" } });
    expect(account.pickFields("nonsense", ["password"])).toEqual({});
  });

  it("calls Chabi with the session's access token and adds a QR code to the TOTP setup", async () => {
    const access = fresh();
    jar.set("wallet_at", { value: access });
    jar.set("wallet_rt", { value: "chr_1" });
    const uri = "otpauth://totp/Digital%20wallet:ada@example.com?secret=JBSWY3DPEHPK3PXP&issuer=Digital%20wallet";
    const calls = chabiAnswers({ status: 200, body: { data: { secret: "JBSWY3DPEHPK3PXP", otpauth_uri: uri, expires_in: 600 }, meta: {} } });

    const response = await account.handleAccount(request("/api/account/mfa/totp", { password: "pw-1", role: "admin" }), ["mfa", "totp"]);

    expect(response.status).toBe(200);
    const body = await response.json();
    expect(body.data.secret).toBe("JBSWY3DPEHPK3PXP");
    expect(body.data.qr_svg).toMatch(/^<svg[\s\S]*<\/svg>\s*$/);
    expect(calls[0].url).toBe("http://chabi.test/api/v1/users/me/mfa/totp");
    expect(calls[0].headers.get("authorization")).toBe(`Bearer ${access}`);
    expect(calls[0].body).toEqual({ password: "pw-1" });
  });

  it("answers 204 for Chabi's empty answers", async () => {
    jar.set("wallet_at", { value: fresh() });
    chabiAnswers({ status: 204 });
    const response = await account.handleAccount(request("/api/account/sessions/s2", undefined, "DELETE"), ["sessions", "s2"]);
    expect(response.status).toBe(204);
  });

  it("tells the browser the session is gone when there is none, or when Chabi refuses the token", async () => {
    const none = await account.handleAccount(request("/api/account/mfa", undefined, "GET"), ["mfa"]);
    expect(none.status).toBe(401);
    expect(none.headers.get("x-session")).toBe("expired");

    jar.set("wallet_at", { value: fresh() });
    jar.set("wallet_rt", { value: "chr_1" });
    chabiAnswers({ status: 401, body: { error: { code: "invalid_token", message: "revoked" } } });
    const refused = await account.handleAccount(request("/api/account/mfa", undefined, "GET"), ["mfa"]);
    expect(refused.status).toBe(401);
    expect(refused.headers.get("x-session")).toBe("expired");
    expect(jar.has("wallet_rt")).toBe(false);
  });

  it("passes a wrong password on as an error without ending the session", async () => {
    jar.set("wallet_at", { value: fresh() });
    jar.set("wallet_rt", { value: "chr_1" });
    chabiAnswers({ status: 401, body: { error: { code: "invalid_credentials", message: "wrong" } } });
    const response = await account.handleAccount(request("/api/account/mfa/totp", { password: "nope" }), ["mfa", "totp"]);
    expect(response.status).toBe(401);
    expect(response.headers.get("x-session")).toBeNull();
    expect((await response.json()).code).toBe("invalid_credentials");
    expect(jar.has("wallet_rt")).toBe(true);
  });
});

describe("chabi answers", () => {
  it("reads the MFA challenge from error.details", () => {
    const error = new chabi.ChabiError(401, "mfa_required", { mfa_token: "t", expires_in: "120" });
    expect(chabi.readMfaChallenge(error)).toEqual({ mfaToken: "t", expiresIn: 120, webauthn: false });
    expect(chabi.readMfaChallenge(new chabi.ChabiError(401, "invalid_credentials"))).toBeNull();
    expect(chabi.errorDetails({ error: { code: "x", details: { a: "1", b: 2, c: { nested: true } } } })).toEqual({ a: "1", b: "2" });
  });

  it("reads a new device's token from the sign-in answer, and none from a known one", () => {
    expect(chabi.readTokens(tokens({ device: { id: "d", token: "chd_1" } })).deviceToken).toBe("chd_1");
    expect(chabi.readTokens(tokens({ device: { id: "d" } })).deviceToken).toBeUndefined();
  });
});
