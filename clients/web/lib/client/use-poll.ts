"use client";

import { useCallback, useEffect, useRef, useState } from "react";

interface PollState<T> {
  key: string | null;
  data?: T;
  error?: Error;
  loaded: boolean;
}

export interface Poll<T> {
  data: T | undefined;
  error: Error | undefined;
  /** True until the first answer (or error) for the current key. */
  loading: boolean;
  /** Load again now (after a change the page made itself). */
  refresh: () => void;
}

/**
 * Loads `load()` now and then every `intervalMs` until `until(data)` holds, for as long as `key` stays the same.
 * Pass a null key to stop. The backend is eventually consistent (a new customer or wallet appears a moment after
 * the write), so most pages poll rather than read once.
 */
export function usePoll<T>(
  key: string | null,
  load: () => Promise<T>,
  { intervalMs = 3000, until }: { intervalMs?: number; until?: (data: T) => boolean } = {},
): Poll<T> {
  const [state, setState] = useState<PollState<T>>({ key: null, loaded: false });
  const [tick, setTick] = useState(0);
  const loadRef = useRef(load);
  const untilRef = useRef(until);

  useEffect(() => {
    loadRef.current = load;
    untilRef.current = until;
  });

  useEffect(() => {
    if (key === null) return;
    let cancelled = false;
    let timer: ReturnType<typeof setTimeout> | undefined;

    const run = async () => {
      try {
        const data = await loadRef.current();
        if (cancelled) return;
        setState({ key, data, loaded: true });
        if (untilRef.current?.(data)) return;
      } catch (error) {
        if (cancelled) return;
        // Keep the last good data: a failed poll should not blank the page.
        setState((previous) => ({
          key,
          data: previous.key === key ? previous.data : undefined,
          error: error instanceof Error ? error : new Error(String(error)),
          loaded: true,
        }));
      }
      timer = setTimeout(run, intervalMs);
    };

    void run();
    return () => {
      cancelled = true;
      clearTimeout(timer);
    };
  }, [key, intervalMs, tick]);

  const refresh = useCallback(() => setTick((value) => value + 1), []);
  const current = state.key === key ? state : undefined;
  return {
    data: current?.data,
    error: current?.error,
    loading: key !== null && !current?.loaded,
    refresh,
  };
}
