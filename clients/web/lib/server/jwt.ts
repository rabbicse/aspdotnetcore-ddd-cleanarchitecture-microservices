/**
 * Reads the claims of a Chabi access token *without verifying it*. The APIs verify every token; this app only
 * needs the expiry (to refresh in time) and the subject and permissions (to shape the UI). Never use these
 * claims to authorize anything.
 */

export interface AccessClaims {
  sub: string;
  /** Seconds since the epoch. */
  exp: number;
  /** Chabi's session id (the `id` in `GET /api/v1/users/me/sessions`); empty when the token has none. */
  sid: string;
  roles: string[];
  permissions: string[];
}

export function readClaims(token: string): AccessClaims | null {
  const payload = token.split(".")[1];
  if (!payload) return null;
  try {
    const json: unknown = JSON.parse(Buffer.from(payload, "base64url").toString("utf8"));
    if (typeof json !== "object" || json === null) return null;
    const claims = json as Record<string, unknown>;
    if (typeof claims.sub !== "string" || typeof claims.exp !== "number") return null;
    return {
      sub: claims.sub,
      exp: claims.exp,
      sid: typeof claims.sid === "string" ? claims.sid : "",
      roles: strings(claims.roles),
      permissions: strings(claims.permissions),
    };
  } catch {
    return null;
  }
}

/** True when the token expires within `marginSeconds` (default 30 s), so a request would race its expiry. */
export function expiresSoon(claims: AccessClaims, nowMs: number, marginSeconds = 30): boolean {
  return claims.exp * 1000 - nowMs <= marginSeconds * 1000;
}

function strings(value: unknown): string[] {
  if (Array.isArray(value)) return value.filter((item): item is string => typeof item === "string");
  if (typeof value === "string") return value.split(" ").filter(Boolean);
  return [];
}
