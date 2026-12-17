import { chabiSettings } from "./config";

/**
 * The few Chabi calls the web app makes, server side only (docs/identity.md). The app signs in through the public
 * application `wallet-app`: a client_id and no secret.
 */

export interface Tokens {
  accessToken: string;
  refreshToken: string;
  /** Seconds. */
  expiresIn: number;
}

/** An error answered by Chabi. `code` is stable (invalid_credentials, account_locked, …); show text based on it. */
export class ChabiError extends Error {
  constructor(
    readonly status: number,
    readonly code: string,
  ) {
    super(`Chabi answered ${status} ${code}`);
    this.name = "ChabiError";
  }
}

const timeoutMs = 15_000;

export async function register(name: string, email: string, password: string): Promise<void> {
  const { clientId } = chabiSettings();
  await send("/api/v1/auth/register", json({ client_id: clientId, email, password, ...(name ? { name } : {}) }));
}

export async function login(email: string, password: string): Promise<Tokens> {
  const { clientId } = chabiSettings();
  return readTokens(await send("/api/v1/auth/login", json({ client_id: clientId, email, password })));
}

/**
 * Refresh tokens are single use: the answer carries the next one (and a reused token revokes the whole session).
 * This is the direct-login companion of `/auth/login`: JSON in, `{"data": tokens}` out, errors as
 * `{"error": {"code"}}` (`invalid_refresh_token`, `refresh_token_reused`, ...). Chabi's OAuth endpoint
 * (`/api/v1/oauth/token`, form, `grant_type=refresh_token`) would do the same; the app uses the REST one throughout.
 */
export async function refresh(refreshToken: string): Promise<Tokens> {
  const { clientId } = chabiSettings();
  return readTokens(await send("/api/v1/auth/refresh", json({ client_id: clientId, refresh_token: refreshToken })));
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
  await send("/api/v1/auth/logout", json({ client_id: clientId, refresh_token: refreshToken }));
}

function json(body: Record<string, string>) {
  return { body: JSON.stringify(body), headers: { "Content-Type": "application/json" } };
}

async function send(path: string, init: { body: BodyInit; headers?: Record<string, string> }): Promise<unknown> {
  const { url } = chabiSettings();
  let response: Response;
  try {
    response = await fetch(`${url}${path}`, {
      method: "POST",
      ...init,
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
  if (!response.ok) throw new ChabiError(response.status, errorCode(body));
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

/** Token fields sit at the top level or under `data`, depending on the endpoint. */
export function readTokens(body: unknown): Tokens {
  const outer = (typeof body === "object" && body !== null ? body : {}) as Record<string, unknown>;
  const data = (typeof outer.data === "object" && outer.data !== null ? outer.data : outer) as Record<string, unknown>;
  const { access_token, refresh_token, expires_in } = data;
  if (typeof access_token !== "string" || typeof refresh_token !== "string") {
    throw new ChabiError(502, "unexpected_response");
  }
  return {
    accessToken: access_token,
    refreshToken: refresh_token,
    expiresIn: typeof expires_in === "number" ? expires_in : Number(expires_in) || 900,
  };
}
