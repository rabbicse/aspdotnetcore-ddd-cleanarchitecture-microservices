/**
 * Paging of the wallet's history lists (transfers, withdrawals, ledger), the same rules as the mobile app's
 * `wallet_history.dart`.
 *
 * Transfers and withdrawals page with `offset`; one that arrives between two pages shifts the next page by one, so
 * items already shown are dropped by id. The ledger has no `offset`: "Load more" asks again from the newest with a
 * larger `limit`, up to 500. A reload (a poll, a live push, a started operation) re-reads from the newest as many as
 * are shown.
 */

/** How many items one "Load more" asks for, and the most the API returns in one request (`limit` 1..500). */
export const historyPageSize = 50;
export const historyMaxLimit = 500;

export interface HistoryPage<T> {
  /** Newest first. */
  items: T[];
  /** Whether the last page came back full, so there may be more. */
  hasMore: boolean;
}

/** Whether a read of `limit` items that returned `received` may have left older ones. */
export function hasMore(received: number, limit: number, offsetPaging: boolean): boolean {
  return received >= limit && (offsetPaging || limit < historyMaxLimit);
}

/** The `limit` a reload asks for: as many as are shown, at least one page, at most the API's maximum. */
export function reloadLimit(shown: number): number {
  return Math.min(Math.max(shown, historyPageSize), historyMaxLimit);
}

/** The ledger's next `limit` (no offset): one page more than is shown, at most the API's maximum. */
export function nextLimit(shown: number): number {
  return Math.min(shown + historyPageSize, historyMaxLimit);
}

/** The next (older) page appended to what is shown, without the items already there. */
export function appendPage<T>(current: T[], page: T[], idOf: (item: T) => string): HistoryPage<T> {
  const shown = new Set(current.map(idOf));
  return {
    items: [...current, ...page.filter((item) => !shown.has(idOf(item)))],
    hasMore: page.length >= historyPageSize,
  };
}

/**
 * A reload's answer merged with what is shown: the newest `reloaded` replace their old copies; when more are shown
 * than the reload could ask for (over 500), the shown items older than the last one it returned stay.
 */
export function mergeReload<T>(current: T[], reloaded: T[], limit: number, idOf: (item: T) => string, offsetPaging: boolean): HistoryPage<T> {
  if (current.length <= limit) return { items: reloaded, hasMore: hasMore(reloaded.length, limit, offsetPaging) };
  const fresh = new Set(reloaded.map(idOf));
  let last = -1;
  current.forEach((item, index) => {
    if (fresh.has(idOf(item))) last = index;
  });
  return { items: [...reloaded, ...current.slice(last + 1).filter((item) => !fresh.has(idOf(item)))], hasMore: true };
}

/** The ids that were in progress before and are final now: the operations that just ended. */
export function settledIds<T>(before: T[], after: T[], idOf: (item: T) => string, pending: (item: T) => boolean): string[] {
  const wasPending = new Set(before.filter(pending).map(idOf));
  return after.filter((item) => wasPending.has(idOf(item)) && !pending(item)).map(idOf);
}
