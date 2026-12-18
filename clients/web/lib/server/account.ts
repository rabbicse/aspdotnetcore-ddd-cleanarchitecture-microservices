import QRCode from "qrcode";
import { ChabiError, send } from "./chabi";
import { authMode } from "./config";
import { problemResponse } from "./proxy";
import { clearTokens, isHttps, resolveSession, sessionExpiredHeader } from "./session";
import { callerOf, chabiProblem } from "./sign-in";

/**
 * The account (security) page's calls: /api/account/{path} → Chabi's /api/v1/users/me/{path}, with the signed-in
 * user's access token added here from the httpOnly cookie. Only the routes below pass, each with the body fields it
 * may carry; anything else is a 404. The answers (TOTP secret, recovery codes, lists) go to the page as Chabi sent
 * them, under `data`.
 */

type Method = "GET" | "POST" | "DELETE";

export interface AccountRoute {
  method: Method;
  /** Local path under /api/account; `:id` is one id segment. */
  path: string;
  /** Chabi path; `:id` is replaced by the same segment. */
  chabi: string;
  /** Body fields passed on (strings, or the WebAuthn credential object); others are dropped. */
  fields?: readonly string[];
}

export const accountRoutes: readonly AccountRoute[] = [
  { method: "GET", path: "profile", chabi: "/api/v1/users/me" },
  { method: "POST", path: "password", chabi: "/api/v1/users/me/password", fields: ["current_password", "new_password"] },
  // Authenticator app (TOTP) and recovery codes.
  { method: "GET", path: "mfa", chabi: "/api/v1/users/me/mfa" },
  { method: "POST", path: "mfa/totp", chabi: "/api/v1/users/me/mfa/totp", fields: ["password"] },
  { method: "POST", path: "mfa/totp/confirm", chabi: "/api/v1/users/me/mfa/totp/confirm", fields: ["mfa_code"] },
  { method: "POST", path: "mfa/recovery-codes", chabi: "/api/v1/users/me/mfa/recovery-codes", fields: ["password", "mfa_code"] },
  { method: "POST", path: "mfa/disable", chabi: "/api/v1/users/me/mfa/disable", fields: ["password", "mfa_code"] },
  // Security keys: a second step after the password.
  { method: "GET", path: "mfa/webauthn", chabi: "/api/v1/users/me/mfa/webauthn" },
  { method: "POST", path: "mfa/webauthn", chabi: "/api/v1/users/me/mfa/webauthn", fields: ["password", "mfa_code"] },
  { method: "POST", path: "mfa/webauthn/confirm", chabi: "/api/v1/users/me/mfa/webauthn/confirm", fields: ["registration_id", "name", "credential"] },
  { method: "POST", path: "mfa/webauthn/:id/remove", chabi: "/api/v1/users/me/mfa/webauthn/:id/remove", fields: ["password"] },
  // Passkeys: sign in without a password.
  { method: "GET", path: "passkeys", chabi: "/api/v1/users/me/passkeys" },
  { method: "POST", path: "passkeys", chabi: "/api/v1/users/me/passkeys", fields: ["password", "mfa_code"] },
  { method: "POST", path: "passkeys/confirm", chabi: "/api/v1/users/me/passkeys/confirm", fields: ["registration_id", "name", "credential"] },
  { method: "POST", path: "passkeys/:id/remove", chabi: "/api/v1/users/me/passkeys/:id/remove", fields: ["password"] },
  // Sessions (signed-in devices).
  { method: "GET", path: "sessions", chabi: "/api/v1/users/me/sessions?limit=50" },
  { method: "DELETE", path: "sessions/:id", chabi: "/api/v1/users/me/sessions/:id" },
];

const idPattern = /^[A-Za-z0-9_-]{1,128}$/;

/** The Chabi path for a local method and path, or null when it is not allowed. */
export function matchAccountRoute(method: string, segments: string[]): { route: AccountRoute; chabiPath: string } | null {
  for (const route of accountRoutes) {
    if (route.method !== method) continue;
    const pattern = route.path.split("/");
    if (pattern.length !== segments.length) continue;
    let id: string | null = null;
    const matches = pattern.every((part, index) => {
      if (part !== ":id") return part === segments[index];
      if (!idPattern.test(segments[index])) return false;
      id = segments[index];
      return true;
    });
    if (!matches) continue;
    return { route, chabiPath: id === null ? route.chabi : route.chabi.replace(":id", id) };
  }
  return null;
}

/** Only the route's own fields, and only strings (the WebAuthn `credential` is an object). */
export function pickFields(body: unknown, fields: readonly string[]): Record<string, unknown> {
  const source = typeof body === "object" && body !== null && !Array.isArray(body) ? (body as Record<string, unknown>) : {};
  const picked: Record<string, unknown> = {};
  for (const field of fields) {
    const value = source[field];
    if (field === "credential") {
      if (typeof value === "object" && value !== null && !Array.isArray(value)) picked[field] = value;
    } else if (typeof value === "string" && value !== "") {
      picked[field] = value;
    }
  }
  return picked;
}

/** Chabi codes that mean the access token itself was refused (the session was ended elsewhere). */
const refusedToken = new Set(["invalid_token", "unauthenticated"]);

export async function handleAccount(request: Request, segments: string[]): Promise<Response> {
  if (authMode() !== "chabi") return problemResponse(404, "Not Found", "Accounts are off (AUTH_MODE=none).");
  const match = matchAccountRoute(request.method, segments);
  if (!match) return problemResponse(404, "Not Found", "Unknown account route.");

  const { session, signedOut } = await resolveSession(isHttps(request));
  if (!session) {
    const response = problemResponse(signedOut ? 401 : 502, "Not signed in", signedOut ? "Sign in again." : "The identity provider could not be reached.");
    if (signedOut) response.headers.set(sessionExpiredHeader, "expired");
    return response;
  }

  let body: Record<string, unknown> | undefined;
  if (match.route.fields) {
    let raw: unknown = {};
    try {
      raw = await request.json();
    } catch {
      // An empty or broken body: Chabi says which fields are missing.
    }
    body = pickFields(raw, match.route.fields);
  }

  try {
    const answer = await send(match.route.method, match.chabiPath, { body, accessToken: session.accessToken, caller: callerOf(request) });
    if (answer === null) return new Response(null, { status: 204, headers: { "cache-control": "no-store" } });
    const data = await decorate(match.route, answer);
    return Response.json(data, { headers: { "cache-control": "no-store" } });
  } catch (error) {
    if (error instanceof ChabiError && error.status === 401 && refusedToken.has(error.code)) {
      await clearTokens();
      const response = problemResponse(401, "Not signed in", "Your session ended. Sign in again.");
      response.headers.set(sessionExpiredHeader, "expired");
      return response;
    }
    return chabiProblem(error, "Request failed");
  }
}

/**
 * Adds what the page needs and Chabi does not send: the TOTP setup gets the `otpauth://` address as a QR code (SVG,
 * drawn here, so no QR library ships to the browser and the address goes to no third party).
 */
async function decorate(route: AccountRoute, answer: unknown): Promise<unknown> {
  if (route.path !== "mfa/totp") return answer;
  const data = (answer as { data?: { otpauth_uri?: unknown } }).data;
  if (!data || typeof data.otpauth_uri !== "string") return answer;
  const qrSvg = await QRCode.toString(data.otpauth_uri, { type: "svg", errorCorrectionLevel: "M", margin: 1 });
  return { ...(answer as object), data: { ...data, qr_svg: qrSvg } };
}
