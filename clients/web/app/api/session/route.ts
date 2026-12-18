import { authMode } from "@/lib/server/config";
import { logout } from "@/lib/server/chabi";
import { clearTokens, currentSession, isHttps } from "@/lib/server/session";

/**
 * GET: who is signed in (subject, Chabi session id, roles, permissions; never the token). DELETE: sign out (the
 * device cookie stays: it names this browser, not the session).
 * With auth off, GET answers `{ mode: "none", user: null }`, so the client can ask once at start-up.
 */

export async function GET(request: Request) {
  const mode = authMode();
  if (mode === "none") return Response.json({ mode, user: null });
  const session = await currentSession(isHttps(request));
  const user = session
    ? { id: session.claims.sub, sessionId: session.claims.sid, roles: session.claims.roles, permissions: session.claims.permissions }
    : null;
  return Response.json({ mode, user }, { headers: { "cache-control": "no-store" } });
}

export async function DELETE() {
  const refreshToken = await clearTokens();
  if (refreshToken && authMode() === "chabi") {
    // Ends the session at Chabi too. The cookies are gone either way.
    await logout(refreshToken).catch(() => undefined);
  }
  return new Response(null, { status: 204 });
}
