/**
 * Where browsers open the live-updates WebSocket, read at request time (one image runs anywhere): an absolute URL
 * (ws://localhost:18086/ws, the realtime overlay) or a path behind the gateway (/realtime/ws). Set it empty to turn
 * live updates off; the pages then only poll.
 */
export function realtimePublicUrl(): string | null {
  const value = (process.env.REALTIME_PUBLIC_URL ?? "ws://localhost:18086/ws").trim();
  return value || null;
}
