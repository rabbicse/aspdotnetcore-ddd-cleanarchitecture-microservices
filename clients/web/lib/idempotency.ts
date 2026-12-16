import { ApiError } from "./api/http";

/**
 * Idempotency keys for money movements (top-ups, transfers, withdrawals).
 *
 * One key per *attempt*: the first submit of a request gets a fresh key. If the outcome is unknown (network error,
 * timeout, 5xx), the key is kept, and submitting the same request again re-sends it, so the server answers with the
 * first result instead of moving the money twice. Once a definite answer arrives (2xx or 4xx), or the request
 * changes (another amount or recipient), the next submit is a new attempt with a new key.
 */
export class IdempotencyKeys {
  private readonly pending = new Map<string, { fingerprint: string; key: string }>();

  constructor(private readonly newKey: () => string = () => crypto.randomUUID()) {}

  /** The key for this operation and request body: the pending one when the body is the same, else a new one. */
  keyFor(operation: string, fingerprint: string): string {
    const current = this.pending.get(operation);
    if (current && current.fingerprint === fingerprint) return current.key;
    const key = this.newKey();
    this.pending.set(operation, { fingerprint, key });
    return key;
  }

  /** The attempt is over: the next request for this operation gets a new key. */
  settle(operation: string): void {
    this.pending.delete(operation);
  }

  /** Whether a retry of an unknown outcome is waiting for this operation. */
  hasPending(operation: string): boolean {
    return this.pending.has(operation);
  }
}

/**
 * Sends `send(key)` with the right key for `operation` and `body`, and decides whether the attempt is over.
 * The body's JSON is the fingerprint, so changing any field starts a new attempt.
 */
export async function sendIdempotent<T>(
  keys: IdempotencyKeys,
  operation: string,
  body: unknown,
  send: (key: string) => Promise<T>,
): Promise<T> {
  const key = keys.keyFor(operation, JSON.stringify(body));
  try {
    const result = await send(key);
    keys.settle(operation);
    return result;
  } catch (error) {
    // Keep the key only when we cannot know whether the server acted on the request.
    if (!(error instanceof ApiError && error.retryable)) keys.settle(operation);
    throw error;
  }
}
