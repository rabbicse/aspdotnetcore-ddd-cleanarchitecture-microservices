import { authMode } from "@/lib/server/config";
import { realtimePublicUrl } from "@/lib/server/realtime-config";
import { currentSession, isHttps } from "@/lib/server/session";
import type { RealtimeConfig } from "@/lib/realtime";

/**
 * GET: where the browser opens the live-updates WebSocket (REALTIME_PUBLIC_URL, read at request time) and, signed in
 * through Chabi, the current access token for the handshake.
 *
 * Route handlers cannot upgrade a connection to a WebSocket, so the /backend proxy cannot carry it: the browser
 * connects to Realtime (or the gateway) itself, and browsers cannot set an Authorization header on a WebSocket. The
 * token therefore reaches browser JavaScript here, which the rest of the app avoids (httpOnly cookies). It is the
 * short-lived access token only (15 minutes), kept in memory for the handshake, never stored; the refresh token stays
 * in its cookie.
 */
export async function GET(request: Request) {
  const headers = { "cache-control": "no-store" };
  const url = realtimePublicUrl();
  if (!url || authMode() === "none") return Response.json({ url, token: null } satisfies RealtimeConfig, { headers });

  const session = await currentSession(isHttps(request));
  if (!session) return Response.json({ url: null, token: null } satisfies RealtimeConfig, { status: 401, headers });
  return Response.json({ url, token: session.accessToken } satisfies RealtimeConfig, { headers });
}
