/**
 * Live updates from the Realtime service (microservices/Realtime): pure helpers, no browser APIs, so they are unit
 * tested. The hook that opens the socket is lib/client/use-realtime.ts.
 *
 * A push says only what changed (type, ids, status, occurredOn); the page re-reads the resource through the API.
 * Pushes are best effort: nothing is replayed after a disconnect, so the page also re-reads on every (re)connect,
 * which the server announces with a "hello" message.
 */

/** The subprotocol the server selects; the token, if any, rides in a second one ("access_token.<jwt>"). */
export const realtimeSubprotocol = "realtime.v1";

/** What /api/realtime answers: where to connect and, signed in through Chabi, the access token for the handshake. */
export interface RealtimeConfig {
  url: string | null;
  token: string | null;
}

export interface Push {
  type: string; // "hello" on (re)connect, else the event name without its version, e.g. "wallet.topped-up"
  event?: string;
  eventId?: string;
  occurredOn?: string;
  status?: string;
  customerId?: string;
  walletId?: string;
  topUpId?: string;
  transferId?: string;
  senderWalletId?: string;
  recipientWalletId?: string;
  withdrawalId?: string;
}

/**
 * The socket URL: `base` may be absolute (ws://, wss://, http(s):// is converted) or a path such as /realtime/ws
 * behind the gateway (resolved against the page). Without a token (auth off), the wallet and customer are passed as
 * filters; with one, the server picks the user's own events from the token and refuses filters.
 */
export function buildSocketUrl(
  base: string,
  pageUrl: string,
  filters: { walletId?: string | null; customerId?: string | null },
  signedIn: boolean,
): string {
  const url = new URL(base, pageUrl);
  if (url.protocol === "http:") url.protocol = "ws:";
  if (url.protocol === "https:") url.protocol = "wss:";
  if (!signedIn) {
    if (filters.walletId) url.searchParams.set("walletId", filters.walletId);
    if (filters.customerId) url.searchParams.set("customerId", filters.customerId);
  }
  return url.toString();
}

/** Browsers cannot set headers on a WebSocket, so the token travels as a subprotocol. */
export function socketProtocols(token: string | null): string[] {
  return token ? [realtimeSubprotocol, `access_token.${token}`] : [realtimeSubprotocol];
}

/** Reconnect delay: 1 s doubling to 30 s, with up to 50 % jitter so many tabs do not reconnect in step. */
export function reconnectDelayMs(attempt: number, random: () => number = Math.random): number {
  const base = Math.min(30_000, 1000 * 2 ** Math.max(0, attempt));
  return Math.round(base * (0.5 + random() * 0.5));
}

/** Reads one message; anything that is not a JSON object with a string `type` is ignored. */
export function parsePush(data: unknown): Push | null {
  if (typeof data !== "string") return null;
  try {
    const value: unknown = JSON.parse(data);
    if (typeof value !== "object" || value === null) return null;
    const push = value as Record<string, unknown>;
    return typeof push.type === "string" ? (push as unknown as Push) : null;
  } catch {
    return null;
  }
}

/** Whether a push is about this wallet or customer (a "hello" always is: re-read after a reconnect). */
export function concerns(push: Push, target: { walletId?: string | null; customerId?: string | null }): boolean {
  if (push.type === "hello") return true;
  const wallet = target.walletId?.toLowerCase();
  const customer = target.customerId?.toLowerCase();
  const wallets = [push.walletId, push.senderWalletId, push.recipientWalletId].map((id) => id?.toLowerCase());
  return (!!wallet && wallets.includes(wallet)) || (!!customer && push.customerId?.toLowerCase() === customer);
}
