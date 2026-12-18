"use client";

import { useCallback, useEffect, useRef, useState } from "react";
import { appendPage, hasMore, historyPageSize, mergeReload, nextLimit, reloadLimit, settledIds } from "../history";

export interface HistoryOptions<T> {
  /** Reads `limit` items after skipping `offset` of the newest (the ledger ignores `offset`). */
  fetch: (offset: number, limit: number) => Promise<T[]>;
  idOf: (item: T) => string;
  /** True for transfers and withdrawals (`limit` + `offset`); false for the ledger (`limit` only, up to 500). */
  offsetPaging: boolean;
  /** How often to re-read when nothing shown is in progress. */
  intervalMs: number;
  /** An item still in progress (a transfer in Screening, a withdrawal PayoutPending): followed every `followMs`. */
  pending?: (item: T) => boolean;
  followMs?: number;
  /** Called when an item that was in progress is final now (the balance and the ledger changed). */
  onSettled?: () => void;
}

export interface History<T> {
  /** Newest first; undefined until the first answer. */
  items: T[] | undefined;
  hasMore: boolean;
  /** True until the first answer (or error) for the current key. */
  loading: boolean;
  /** The last reload's error (the items loaded before stay). */
  error: Error | undefined;
  loadingMore: boolean;
  loadMoreError: Error | undefined;
  /** Re-read from the newest now (a push, a started operation). */
  refresh: () => void;
  loadMore: () => void;
}

interface State<T> {
  key: string | null;
  items?: T[];
  hasMore: boolean;
  error?: Error;
  loadingMore: boolean;
  loadMoreError?: Error;
}

const asError = (error: unknown) => (error instanceof Error ? error : new Error(String(error)));

/**
 * One of a wallet's history lists, newest first, a page at a time (paging rules in lib/history.ts). Re-reads from
 * the newest every `intervalMs`, or every `followMs` while an item shown is in progress, until `key` changes.
 * Pass a null key to stop.
 */
export function useHistory<T>(key: string | null, options: HistoryOptions<T>): History<T> {
  const [state, setState] = useState<State<T>>({ key: null, hasMore: false, loadingMore: false });
  const [tick, setTick] = useState(0);
  const optionsRef = useRef(options);
  const stateRef = useRef(state);
  // Bumped by "Load more": a reload that started before it must not overwrite the longer list.
  const generation = useRef(0);

  useEffect(() => {
    optionsRef.current = options;
    stateRef.current = state;
  });

  const { intervalMs, followMs = 2000 } = options;

  useEffect(() => {
    if (key === null) return;
    let cancelled = false;
    let timer: ReturnType<typeof setTimeout> | undefined;

    const schedule = (items: T[] | undefined) => {
      const { pending } = optionsRef.current;
      const following = pending !== undefined && (items ?? []).some(pending);
      timer = setTimeout(run, following ? followMs : intervalMs);
    };

    const run = async () => {
      const current = stateRef.current.key === key ? stateRef.current : undefined;
      // A "Load more" is under way: try again shortly rather than race it.
      if (current?.loadingMore) {
        timer = setTimeout(run, followMs);
        return;
      }
      const { fetch, idOf, offsetPaging, pending, onSettled } = optionsRef.current;
      const shown = current?.items ?? [];
      const limit = reloadLimit(shown.length);
      const started = generation.current;
      try {
        const reloaded = await fetch(0, limit);
        if (cancelled) return;
        if (started !== generation.current) {
          timer = setTimeout(run, followMs);
          return;
        }
        const page = mergeReload(shown, reloaded, limit, idOf, offsetPaging);
        const next: State<T> = { key, items: page.items, hasMore: page.hasMore, loadingMore: false };
        stateRef.current = next;
        setState(next);
        if (pending && onSettled && settledIds(shown, page.items, idOf, pending).length > 0) onSettled();
        schedule(page.items);
      } catch (error) {
        if (cancelled) return;
        // Keep the last good items: a failed poll should not blank the list.
        const next: State<T> = { ...(current ?? { hasMore: false, loadingMore: false }), key, error: asError(error) };
        stateRef.current = next;
        setState(next);
        schedule(next.items);
      }
    };

    void run();
    return () => {
      cancelled = true;
      clearTimeout(timer);
    };
  }, [key, intervalMs, followMs, tick]);

  const refresh = useCallback(() => setTick((value) => value + 1), []);

  const loadMore = useCallback(() => {
    const current = stateRef.current;
    if (current.key !== key || !current.items || !current.hasMore || current.loadingMore) return;
    const { fetch, idOf, offsetPaging } = optionsRef.current;
    const generationAtStart = ++generation.current;
    const shown = current.items;
    const loading: State<T> = { ...current, loadingMore: true, loadMoreError: undefined };
    stateRef.current = loading;
    setState(loading);

    const read = offsetPaging
      ? fetch(shown.length, historyPageSize).then((page) => appendPage(shown, page, idOf))
      : (() => {
          const limit = nextLimit(shown.length);
          return fetch(0, limit).then((items) => ({ items, hasMore: hasMore(items.length, limit, false) }));
        })();

    read.then(
      (page) => {
        if (generation.current !== generationAtStart || stateRef.current.key !== key) return;
        const next: State<T> = { key, items: page.items, hasMore: page.hasMore, loadingMore: false };
        stateRef.current = next;
        setState(next);
      },
      (error: unknown) => {
        if (generation.current !== generationAtStart || stateRef.current.key !== key) return;
        const next: State<T> = { ...stateRef.current, loadingMore: false, loadMoreError: asError(error) };
        stateRef.current = next;
        setState(next);
      },
    );
  }, [key]);

  const current = state.key === key ? state : undefined;
  return {
    items: current?.items,
    hasMore: current?.hasMore ?? false,
    loading: key !== null && current === undefined,
    error: current?.error,
    loadingMore: current?.loadingMore ?? false,
    loadMoreError: current?.loadMoreError,
    refresh,
    loadMore,
  };
}
