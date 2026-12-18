import { chabiSettings } from "./config";

/**
 * The Chabi calls the web app makes, server side only (docs/identity.md). The app signs in through the public
 * application `wallet-app`: a client_id and no secret. Request and answer shapes follow Chabi's src/api/openapi.yaml.
 *
 * The server calls Chabi without an Origin header (it is not a browser), so a public application's `allowed_origins`
 * do not apply here; WebAuthn answers carry the browser's origin inside them, which Chabi checks against the app's
 * `webauthn_origins`.
 */

export interface Tokens {
  accessToken: string;
  refreshToken: string;
  /** Seconds. */
  expiresIn: number;
  /**
   * The device token (`chd_…`) when this sign-in made a new device: only on an application that tracks devices, only
   * the first time. Kept by the caller and sent as `device_token` on later sign-ins from the same browser.
   */
  deviceToken?: string;
}

/** An error answered by Chabi. `code` is stable (invalid_credentials, account_locked, …); show text based on it. */
export class ChabiError extends Error {
  constructor(
    readonly status: number,
    readonly code: string,
    /** `error.details` (strings only), such as the `mfa_token` of `mfa_required`. Never log it. */
    readonly details: Record<string, string> = {},
  ) {
    super(`Chabi answered ${status} ${code}`);
    this.name = "ChabiError";
  }
}

/** What the browser asked with, passed on so Chabi names the device and the session after it. */
export interface Caller {
  userAgent?: string | null;
}

/** WebAuthn options in their JSON form (binary fields base64url without padding), passed to the browser as they are. */
export type WebAuthnOptionsJson = Record<string, unknown>;

/** A `PublicKeyCredential` in its `toJSON()` form, from the browser. Chabi verifies it. */
export type WebAuthnCredentialJson = Record<string, unknown>;

export interface WebAuthnChallenge {
  challengeId: string;
  publicKey: WebAuthnOptionsJson;
}

/** The password was right and the user has MFA: finish with a code or a security key within `expiresIn` seconds. */
export interface MfaChallenge {
  mfaToken: string;
  expiresIn: number;
  /** The user has a security key for this application's relying party. */
  webauthn: boolean;
}

export type LoginResult = { tokens: Tokens; mfa?: undefined } | { mfa: MfaChallenge; tokens?: undefined };

const timeoutMs = 15_000;

export async function register(name: string, email: string, password: string, caller: Caller = {}): Promise<void> {
  const { clientId } = chabiSettings();
  await send("POST", "/api/v1/auth/register", { body: { client_id: clientId, email, password, ...(name ? { name } : {}) }, caller });
}

/**
 * Direct login. A user with MFA gets `401 mfa_required` with an `mfa_token` in `error.details`: returned as `mfa`, so
 * the caller can ask for the second step.
 */
export async function login(email: string, password: string, deviceToken?: string, caller: Caller = {}): Promise<LoginResult> {
  const { clientId } = chabiSettings();
  try {
    const body = await send("POST", "/api/v1/auth/login", {
      body: { client_id: clientId, email, password, ...(deviceToken ? { device_token: deviceToken } : {}) },
      caller,
    });
    return { tokens: readTokens(body) };
  } catch (error) {
    const mfa = readMfaChallenge(error);
    if (mfa) return { mfa };
    throw error;
  }
}

export interface MfaAnswer {
  mfaToken: string;
  /** A six-digit code from the authenticator app, or a recovery code. */
  code?: string;
  /** Or a security key: the challenge from {@link beginMfaWebAuthn} and the browser's answer. */
  webauthnChallengeId?: string;
  webauthnCredential?: WebAuthnCredentialJson;
  deviceToken?: string;
  /** Skip the step on this device for the tenant's `mfa_remember_days` (applications that track devices). */
  rememberDevice?: boolean;
}

/** The second step: `POST /api/v1/auth/login/mfa` with either a code or both WebAuthn fields, never both. */
export async function loginMfa(answer: MfaAnswer, caller: Caller = {}): Promise<Tokens> {
  const { clientId } = chabiSettings();
  const second = answer.code
    ? { mfa_code: answer.code }
    : { webauthn_challenge_id: answer.webauthnChallengeId, webauthn_credential: answer.webauthnCredential };
  const body = await send("POST", "/api/v1/auth/login/mfa", {
    body: {
      client_id: clientId,
      mfa_token: answer.mfaToken,
      ...second,
      ...(answer.deviceToken ? { device_token: answer.deviceToken } : {}),
      ...(answer.rememberDevice ? { remember_device: true } : {}),
    },
    caller,
  });
  return readTokens(body);
}

/** A challenge for the user's security keys, for `navigator.credentials.get` (`POST /api/v1/auth/login/mfa/webauthn`). */
export async function beginMfaWebAuthn(mfaToken: string, caller: Caller = {}): Promise<WebAuthnChallenge> {
  const { clientId } = chabiSettings();
  return readChallenge(await send("POST", "/api/v1/auth/login/mfa/webauthn", { body: { client_id: clientId, mfa_token: mfaToken }, caller }));
}

/** Passwordless sign-in, step 1 (`CHABI_PASSKEYS=true`): no email; the authenticator offers its passkeys. */
export async function beginPasskeyLogin(caller: Caller = {}): Promise<WebAuthnChallenge> {
  const { clientId } = chabiSettings();
  return readChallenge(await send("POST", "/api/v1/auth/passkey/start", { body: { client_id: clientId }, caller }));
}

/** Passwordless sign-in, step 2. Answers as a completed login: a passkey with user verification stands in for MFA. */
export async function finishPasskeyLogin(
  challengeId: string,
  credential: WebAuthnCredentialJson,
  deviceToken?: string,
  caller: Caller = {},
): Promise<Tokens> {
  const { clientId } = chabiSettings();
  const body = await send("POST", "/api/v1/auth/passkey/finish", {
    body: { client_id: clientId, challenge_id: challengeId, credential, ...(deviceToken ? { device_token: deviceToken } : {}) },
    caller,
  });
  return readTokens(body);
}

/**
 * Refresh tokens are single use: the answer carries the next one (and a reused token revokes the whole session).
 * This is the direct-login companion of `/auth/login`: JSON in, `{"data": tokens}` out, errors as
 * `{"error": {"code"}}` (`invalid_refresh_token`, `refresh_token_reused`, ...). Chabi's OAuth endpoint
 * (`/api/v1/oauth/token`, form, `grant_type=refresh_token`) would do the same; the app uses the REST one throughout.
 */
export async function refresh(refreshToken: string): Promise<Tokens> {
  const { clientId } = chabiSettings();
  return readTokens(await send("POST", "/api/v1/auth/refresh", { body: { client_id: clientId, refresh_token: refreshToken } }));
}

/**
 * Whether Chabi refused the refresh token itself (expired, reused, revoked, account disabled, unknown client): the
 * user has to sign in again. Anything else (Chabi unreachable or failing, rate limited, an unexpected answer) may
 * pass, so the session is kept for the next try.
 */
export function isRefusal(error: unknown): boolean {
  return error instanceof ChabiError && error.status >= 400 && error.status < 500 && error.status !== 408 && error.status !== 429;
}

export async function logout(refreshToken: string): Promise<void> {
  const { clientId } = chabiSettings();
  await send("POST", "/api/v1/auth/logout", { body: { client_id: clientId, refresh_token: refreshToken } });
}

/** Emails a reset link (CHABI_PASSWORD_RESET_URL). Chabi answers 202 whether or not the address has an account. */
export async function forgotPassword(email: string, caller: Caller = {}): Promise<void> {
  const { clientId } = chabiSettings();
  await send("POST", "/api/v1/auth/password/forgot", { body: { client_id: clientId, email }, caller });
}

/** Sets the new password with the `chp_…` token (1 hour, single use); Chabi ends every session of the user. */
export async function resetPassword(token: string, newPassword: string, caller: Caller = {}): Promise<void> {
  await send("POST", "/api/v1/auth/password/reset", { body: { token, new_password: newPassword }, caller });
}

/** Re-sends the verification email (CHABI_EMAIL_VERIFICATION_URL); 202 whether or not the address exists. */
export async function requestEmailVerification(email: string, caller: Caller = {}): Promise<void> {
  const { clientId } = chabiSettings();
  await send("POST", "/api/v1/auth/email-verification/request", { body: { client_id: clientId, email }, caller });
}

/** Confirms an address with the `chv_…` token from the email (24 hours, single use). */
export async function confirmEmail(token: string, caller: Caller = {}): Promise<void> {
  await send("POST", "/api/v1/auth/email-verification/confirm", { body: { token }, caller });
}

export interface ChabiRequest {
  body?: unknown;
  /** The user's access token, for `/api/v1/users/me/...`. */
  accessToken?: string;
  caller?: Caller;
}

/**
 * One call to Chabi. Answers the parsed JSON body; a non-2xx answer throws a {@link ChabiError} with Chabi's error
 * code and details. Nothing is logged: bodies hold tokens, secrets and recovery codes.
 */
export async function send(method: "GET" | "POST" | "PATCH" | "DELETE", path: string, request: ChabiRequest = {}): Promise<unknown> {
  const { url } = chabiSettings();
  const headers: Record<string, string> = { Accept: "application/json" };
  if (request.body !== undefined) headers["Content-Type"] = "application/json";
  if (request.accessToken) headers.Authorization = `Bearer ${request.accessToken}`;
  const userAgent = request.caller?.userAgent?.slice(0, 512);
  if (userAgent) headers["User-Agent"] = userAgent;

  let response: Response;
  try {
    response = await fetch(`${url}${path}`, {
      method,
      headers,
      body: request.body === undefined ? undefined : JSON.stringify(request.body),
      // Chabi never redirects; following one could send credentials elsewhere.
      redirect: "manual",
      cache: "no-store",
      signal: AbortSignal.timeout(timeoutMs),
    });
  } catch {
    throw new ChabiError(502, "unreachable");
  }
  const text = await response.text();
  const body = parse(text);
  if (!response.ok) throw new ChabiError(response.status, errorCode(body), errorDetails(body));
  return body;
}

function parse(text: string): unknown {
  try {
    return text ? JSON.parse(text) : null;
  } catch {
    // Never echo the body: it may hold tokens.
    return null;
  }
}

/** Chabi's API answers {"error": {"code": …}}; the OAuth token endpoint {"error": "…"}. */
export function errorCode(body: unknown): string {
  if (typeof body === "object" && body !== null && "error" in body) {
    const error = (body as { error: unknown }).error;
    if (typeof error === "string") return error;
    if (typeof error === "object" && error !== null && typeof (error as { code?: unknown }).code === "string") {
      return (error as { code: string }).code;
    }
  }
  return "unexpected_response";
}

/** `error.details`: a map of strings (Chabi sends numbers and booleans as strings there too). */
export function errorDetails(body: unknown): Record<string, string> {
  const error = isRecord(body) ? body.error : undefined;
  const details = isRecord(error) ? error.details : undefined;
  if (!isRecord(details)) return {};
  const result: Record<string, string> = {};
  for (const [key, value] of Object.entries(details)) {
    if (typeof value === "string") result[key] = value;
    else if (typeof value === "number" || typeof value === "boolean") result[key] = String(value);
  }
  return result;
}

/** The MFA step from a `401 mfa_required`, or null for any other error. */
export function readMfaChallenge(error: unknown): MfaChallenge | null {
  if (!(error instanceof ChabiError) || error.code !== "mfa_required") return null;
  const mfaToken = error.details.mfa_token;
  if (!mfaToken) return null;
  return {
    mfaToken,
    expiresIn: Number(error.details.expires_in) || 300,
    webauthn: error.details.webauthn === "true",
  };
}

/** Token fields sit at the top level or under `data`, depending on the endpoint. */
export function readTokens(body: unknown): Tokens {
  const data = unwrap(body);
  const { access_token, refresh_token, expires_in, device } = data;
  if (typeof access_token !== "string" || typeof refresh_token !== "string") {
    throw new ChabiError(502, "unexpected_response");
  }
  const deviceToken = isRecord(device) && typeof device.token === "string" && device.token ? device.token : undefined;
  return {
    accessToken: access_token,
    refreshToken: refresh_token,
    expiresIn: typeof expires_in === "number" ? expires_in : Number(expires_in) || 900,
    ...(deviceToken ? { deviceToken } : {}),
  };
}

export function readChallenge(body: unknown): WebAuthnChallenge {
  const { challenge_id, public_key } = unwrap(body);
  if (typeof challenge_id !== "string" || !isRecord(public_key)) throw new ChabiError(502, "unexpected_response");
  return { challengeId: challenge_id, publicKey: public_key };
}

function unwrap(body: unknown): Record<string, unknown> {
  const outer = isRecord(body) ? body : {};
  return isRecord(outer.data) ? outer.data : outer;
}

function isRecord(value: unknown): value is Record<string, unknown> {
  return typeof value === "object" && value !== null && !Array.isArray(value);
}
