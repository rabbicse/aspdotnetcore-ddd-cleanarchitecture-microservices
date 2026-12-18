/**
 * Where browsers open the live-updates WebSocket, read at request time (one image runs anywhere). By default the
 * API gateway's WebSocket route (ws://localhost:18090/realtime/ws → realtime:8080/ws); an absolute URL such as
 * ws://localhost:18086/ws reaches the Realtime service directly, and a path (/realtime/ws) is resolved against the
 * page's origin (when a reverse proxy serves the app and the gateway on one origin). Set it empty to turn live
 * updates off; the pages then only poll.
 */
export function realtimePublicUrl(): string | null {
  const value = (process.env.REALTIME_PUBLIC_URL ?? "ws://localhost:18090/realtime/ws").trim();
  return value || null;
}
