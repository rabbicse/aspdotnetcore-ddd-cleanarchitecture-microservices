import { cookies } from "next/headers";
import { isRefusal, refresh, type Tokens } from "./chabi";
import { expiresSoon, readClaims, type AccessClaims } from "./jwt";

/**
 * The signed-in session lives in two httpOnly cookies, so browser JavaScript never sees a token:
 * the access token (short lived) and Chabi's rotating refresh token. Only route handlers call these
 * (cookies can be set there, not in server components).
 */

const accessCookie = "wallet_at";
const refreshCookie = "wallet_rt";
const refreshMaxAgeSeconds = 30 * 24 * 60 * 60;

export interface Session {
  accessToken: string;
  claims: AccessClaims;
}

export async function saveTokens(tokens: Tokens, secure: boolean): Promise<void> {
  const jar = await cookies();
  const options = { httpOnly: true, sameSite: "lax", secure, path: "/" } as const;
  jar.set(accessCookie, tokens.accessToken, { ...options, maxAge: tokens.expiresIn });
  jar.set(refreshCookie, tokens.refreshToken, { ...options, maxAge: refreshMaxAgeSeconds });
}

export async function clearTokens(): Promise<string | undefined> {
  const jar = await cookies();
  const refreshToken = jar.get(refreshCookie)?.value;
  jar.delete(accessCookie);
  jar.delete(refreshCookie);
  return refreshToken;
}

/**
 * The current session, refreshed when the access token is missing or about to expire (the rotated refresh token
 * replaces the old one). Null when signed out or when the refresh failed. A refused refresh token (expired, reused,
 * revoked) signs the user out: the cookies are cleared. When Chabi is only unreachable or failing, the cookies stay
 * and the next request tries again.
 */
export async function currentSession(secure: boolean): Promise<Session | null> {
  const jar = await cookies();
  const accessToken = jar.get(accessCookie)?.value;
  const claims = accessToken ? readClaims(accessToken) : null;
  if (accessToken && claims && !expiresSoon(claims, Date.now())) return { accessToken, claims };

  const refreshToken = jar.get(refreshCookie)?.value;
  if (!refreshToken) return null;
  try {
    const tokens = await refreshOnce(refreshToken);
    await saveTokens(tokens, secure);
    const fresh = readClaims(tokens.accessToken);
    return fresh ? { accessToken: tokens.accessToken, claims: fresh } : null;
  } catch (error) {
    if (isRefusal(error)) await clearTokens();
    return null;
  }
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
