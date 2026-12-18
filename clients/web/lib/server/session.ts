import { cookies } from "next/headers";
import { isRefusal, refresh, type Tokens } from "./chabi";
import { expiresSoon, readClaims, type AccessClaims } from "./jwt";
import { accessCookie, deviceCookie, mfaCookie, refreshCookie } from "./session-cookies";

/**
 * The signed-in session lives in httpOnly cookies, so browser JavaScript never sees a token:
 *
 * - `wallet_at`: the access token (short lived);
 * - `wallet_rt`: Chabi's rotating refresh token;
 * - `wallet_mfa`: between the password and the second step only, Chabi's `mfa_token` (5 minutes; path /api/session);
 * - `wallet_dt`: this browser's device token (`chd_…`; path /api/session), sent with every sign-in so Chabi knows the
 *   device (wallet-app tracks devices): no new-device email for a known browser, and "remember this device" at the MFA
 *   step. It outlives sign-out on purpose: it names the device, not the session.
 *
 * Only route handlers call these (cookies can be set there, not in server components).
 */

const refreshMaxAgeSeconds = 30 * 24 * 60 * 60;
/** Browsers cap cookie lifetimes at 400 days. */
const deviceMaxAgeSeconds = 400 * 24 * 60 * 60;
const sessionPath = "/api/session";

export interface Session {
  accessToken: string;
  claims: AccessClaims;
}

const baseOptions = (secure: boolean) => ({ httpOnly: true, sameSite: "lax", secure, path: "/" }) as const;

export async function saveTokens(tokens: Tokens, secure: boolean): Promise<void> {
  const jar = await cookies();
  const options = baseOptions(secure);
  jar.set(accessCookie, tokens.accessToken, { ...options, maxAge: tokens.expiresIn });
  jar.set(refreshCookie, tokens.refreshToken, { ...options, maxAge: refreshMaxAgeSeconds });
  if (tokens.deviceToken) {
    jar.set(deviceCookie, tokens.deviceToken, { ...options, path: sessionPath, sameSite: "strict", maxAge: deviceMaxAgeSeconds });
  }
}

export async function clearTokens(): Promise<string | undefined> {
  const jar = await cookies();
  const refreshToken = jar.get(refreshCookie)?.value;
  jar.delete(accessCookie);
  jar.delete(refreshCookie);
  return refreshToken;
}

/** The device token of this browser, if an earlier sign-in got one. */
export async function deviceToken(): Promise<string | undefined> {
  return (await cookies()).get(deviceCookie)?.value || undefined;
}

/** Keeps Chabi's `mfa_token` for the second step. It never reaches browser JavaScript. */
export async function saveMfaToken(token: string, expiresIn: number, secure: boolean): Promise<void> {
  const jar = await cookies();
  jar.set(mfaCookie, token, { ...baseOptions(secure), path: sessionPath, sameSite: "strict", maxAge: Math.max(1, Math.min(expiresIn, 600)) });
}

export async function mfaToken(): Promise<string | undefined> {
  return (await cookies()).get(mfaCookie)?.value || undefined;
}

export async function clearMfaToken(): Promise<void> {
  (await cookies()).delete({ name: mfaCookie, path: sessionPath });
}

export interface SessionState {
  session: Session | null;
  /**
   * True when there is no session to keep: never signed in, or Chabi refused the refresh token (the cookies are then
   * cleared). False while a session exists, and when Chabi was only unreachable or failing (the cookies stay).
   */
  signedOut: boolean;
}

/**
 * The current session, refreshed when the access token is missing or about to expire (the rotated refresh token
 * replaces the old one). A refused refresh token (expired, reused, revoked) signs the user out: the cookies are
 * cleared. When Chabi is only unreachable or failing, the cookies stay and the next request tries again.
 */
export async function resolveSession(secure: boolean): Promise<SessionState> {
  const jar = await cookies();
  const accessToken = jar.get(accessCookie)?.value;
  const claims = accessToken ? readClaims(accessToken) : null;
  if (accessToken && claims && !expiresSoon(claims, Date.now())) return { session: { accessToken, claims }, signedOut: false };

  const refreshToken = jar.get(refreshCookie)?.value;
  if (!refreshToken) return { session: null, signedOut: true };
  try {
    const tokens = await refreshOnce(refreshToken);
    await saveTokens(tokens, secure);
    const fresh = readClaims(tokens.accessToken);
    return fresh ? { session: { accessToken: tokens.accessToken, claims: fresh }, signedOut: false } : { session: null, signedOut: false };
  } catch (error) {
    if (isRefusal(error)) {
      await clearTokens();
      return { session: null, signedOut: true };
    }
    return { session: null, signedOut: false };
  }
}

/** {@link resolveSession}, the session only: null when signed out or when the refresh failed. */
export async function currentSession(secure: boolean): Promise<Session | null> {
  return (await resolveSession(secure)).session;
}

/**
 * Chabi's refresh tokens are single use, and a page fires several requests at once. Requests that arrive with the
 * same refresh token share one refresh (and, for a short while, its result) instead of racing and losing the
 * session. This is per server process, which is enough for this demo app.
 */
const refreshes = new Map<string, Promise<Tokens>>();

function refreshOnce(refreshToken: string): Promise<Tokens> {
  let pending = refreshes.get(refreshToken);
  if (!pending) {
    pending = refresh(refreshToken);
    refreshes.set(refreshToken, pending);
    const forget = () => setTimeout(() => refreshes.delete(refreshToken), 30_000);
    pending.then(forget, () => refreshes.delete(refreshToken));
  }
  return pending;
}

/** Whether cookies should be Secure: the request came over HTTPS (directly or through a proxy that says so). */
export function isHttps(request: Request): boolean {
  const forwarded = request.headers.get("x-forwarded-proto")?.split(",")[0]?.trim();
  return (forwarded ?? new URL(request.url).protocol.replace(":", "")) === "https";
}

/** Response header telling the browser its session is gone (see lib/api/http.ts): it goes back to sign-in. */
export const sessionExpiredHeader = "x-session";
