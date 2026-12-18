/**
 * The developer panel's journal: an in-memory bus of what the client sends and receives. The fetch layer
 * (lib/api/http.ts, lib/client/session-api.ts, the document upload) records each call, the realtime hook each push
 * and each socket open or close. Nothing leaves the browser and nothing is persisted; there is no backend for it.
 *
 * Only these request and response headers are ever kept: Idempotency-Key, X-Correlation-Id, traceparent and
 * Idempotency-Replayed. Bodies, cookies and Authorization never reach the journal (the browser holds no token anyway:
 * the proxy adds it on the server).
 */

/** The line a call or push belongs to, the same inks as the UI. */
export type Line = "identity" | "in" | "out" | "bank" | "system";

export interface HttpEntry {
  kind: "http";
  id: number;
  at: number;
  method: string;
  /** How the call travels: through the gateway, straight to a dev tool, to this app's own route handlers, to storage. */
  via: "gateway" | "direct" | "app" | "storage";
  /** The path as the next hop sees it, e.g. /wallet/api/transfers on the gateway. Never a query with a signature. */
  path: string;
  /** null while in flight; 0 when no response arrived. */
  status: number | null;
  durationMs: number | null;
  idempotencyKey?: string;
  correlationId?: string;
  traceparent?: string;
  replayed?: boolean;
  line: Line;
}

export interface PushEntry {
  kind: "push";
  id: number;
  at: number;
  event: string;
  status?: string;
  ids: { name: string; value: string }[];
  line: Line;
}

export interface SocketEntry {
  kind: "socket";
  id: number;
  at: number;
  state: "open" | "closed";
  path: string;
  line: Line;
}

export type JournalEntry = HttpEntry | PushEntry | SocketEntry;

export type RealtimeState = "live" | "polling";

export interface DevBusState {
  /** Newest first, at most {@link journalLimit}. */
  entries: JournalEntry[];
  paused: boolean;
  realtime: RealtimeState;
}

export const journalLimit = 200;

const traceHeaders = ["idempotency-key", "x-correlation-id", "traceparent", "idempotency-replayed"] as const;

/**
 * The headers the journal may show, by lower-case name. Anything else (Authorization, Cookie, …) is dropped, so a
 * token can never be recorded even if a caller passes one.
 */
export function pickTraceHeaders(headers: Headers | Record<string, string> | undefined): Partial<Record<(typeof traceHeaders)[number], string>> {
  const picked: Partial<Record<(typeof traceHeaders)[number], string>> = {};
  if (!headers) return picked;
  const get = (name: string): string | undefined => {
    if (headers instanceof Headers) return headers.get(name) ?? undefined;
    const key = Object.keys(headers).find((candidate) => candidate.toLowerCase() === name);
    return key === undefined ? undefined : headers[key];
  };
  for (const name of traceHeaders) {
    const value = get(name);
    if (value) picked[name] = value;
  }
  return picked;
}

/**
 * Where a browser URL goes. /backend/{kyc,wallet} is forwarded to the gateway under the service's route; the sandbox
 * is reached directly; /api/… are this app's own route handlers; an absolute URL is object storage (a presigned
 * upload), shown without its query, which carries the signature.
 */
export function describeUrl(url: string): { via: HttpEntry["via"]; service: string | null; path: string } {
  if (/^https?:\/\//i.test(url)) {
    try {
      const parsed = new URL(url);
      return { via: "storage", service: "storage", path: `${parsed.host}${parsed.pathname}` };
    } catch {
      return { via: "storage", service: "storage", path: "(storage)" };
    }
  }
  const backend = /^\/backend\/([^/]+)(\/.*)?$/.exec(url);
  if (backend) {
    const [, service, rest = "/"] = backend;
    if (service === "sandbox") return { via: "direct", service, path: rest };
    return { via: "gateway", service, path: `/${service}${rest}` };
  }
  // This app's route handlers; a query (if any) is dropped, as for storage.
  return { via: "app", service: null, path: url.split("?")[0] };
}

/** The line of a call: KYC and sign-in are identity; top-ups money in; transfers out; withdrawals the bank. */
export function lineOfRequest(service: string | null, path: string): Line {
  if (service === "kyc" || /^\/api\/(session|account|realtime)/.test(path)) return "identity";
  if (service === "storage") return "identity";
  if (service === "wallet") {
    if (/top-ups/.test(path)) return "in";
    if (/transfers/.test(path)) return "out";
    if (/withdrawals/.test(path)) return "bank";
  }
  return "system";
}

/** The line of a realtime push, from its type ("wallet.topped-up", "kyc.customer-verified", "hello"). */
export function lineOfPush(type: string): Line {
  if (type.startsWith("kyc.")) return "identity";
  if (/top-?up|topped-up/.test(type)) return "in";
  if (/transfer/.test(type)) return "out";
  if (/withdraw/.test(type)) return "bank";
  return "system";
}

type Listener = () => void;

export interface DevBus {
  getState(): DevBusState;
  subscribe(listener: Listener): () => void;
  /** Records a call when it starts; the returned function completes it with the response (or 0: no response). */
  startHttp(request: { method: string; url: string; headers?: Record<string, string> }): (response: { status: number; headers?: Headers } | null) => void;
  recordPush(push: { type: string; status?: string } & Record<string, unknown>): void;
  recordSocket(state: SocketEntry["state"], url: string): void;
  setRealtime(state: RealtimeState): void;
  setPaused(paused: boolean): void;
  clear(): void;
}

export function createDevBus(now: () => number = Date.now): DevBus {
  let state: DevBusState = { entries: [], paused: false, realtime: "polling" };
  let nextId = 1;
  const listeners = new Set<Listener>();

  const emit = (next: DevBusState) => {
    state = next;
    for (const listener of listeners) listener();
  };
  const add = (entry: JournalEntry) => {
    if (state.paused) return;
    emit({ ...state, entries: [entry, ...state.entries].slice(0, journalLimit) });
  };

  return {
    getState: () => state,
    subscribe(listener) {
      listeners.add(listener);
      return () => listeners.delete(listener);
    },
    startHttp({ method, url, headers }) {
      const started = now();
      const id = nextId++;
      const { via, service, path } = describeUrl(url);
      const sent = pickTraceHeaders(headers);
      add({
        kind: "http",
        id,
        at: started,
        method,
        via,
        path,
        status: null,
        durationMs: null,
        idempotencyKey: sent["idempotency-key"],
        correlationId: sent["x-correlation-id"],
        traceparent: sent.traceparent,
        line: lineOfRequest(service, path),
      });
      return (response) => {
        const received = pickTraceHeaders(response?.headers);
        const entries = state.entries.map((entry) =>
          entry.kind === "http" && entry.id === id
            ? {
                ...entry,
                status: response?.status ?? 0,
                durationMs: Math.max(0, Math.round(now() - started)),
                correlationId: received["x-correlation-id"] ?? entry.correlationId,
                traceparent: received.traceparent ?? entry.traceparent,
                replayed: received["idempotency-replayed"] === "true" || undefined,
              }
            : entry,
        );
        if (entries.some((entry, index) => entry !== state.entries[index])) emit({ ...state, entries });
      };
    },
    recordPush(push) {
      const ids = Object.entries(push)
        .filter(([name, value]) => /Id$/.test(name) && name !== "eventId" && typeof value === "string")
        .map(([name, value]) => ({ name, value: value as string }));
      if (typeof push.eventId === "string") ids.push({ name: "eventId", value: push.eventId });
      add({ kind: "push", id: nextId++, at: now(), event: push.type, status: push.status, ids, line: lineOfPush(push.type) });
    },
    recordSocket(socketState, url) {
      let path = url;
      try {
        const parsed = new URL(url);
        path = `${parsed.host}${parsed.pathname}`;
      } catch {
        // keep as given
      }
      add({ kind: "socket", id: nextId++, at: now(), state: socketState, path, line: "system" });
    },
    setRealtime(realtime) {
      if (state.realtime !== realtime) emit({ ...state, realtime });
    },
    setPaused(paused) {
      if (state.paused !== paused) emit({ ...state, paused });
    },
    clear() {
      emit({ ...state, entries: [] });
    },
  };
}

/** The browser's one journal. */
export const devBus = createDevBus();
