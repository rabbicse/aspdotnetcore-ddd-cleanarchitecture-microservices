"use client";

/** Small JSON helpers over localStorage that never throw (private mode, quota, bad data). */

export function readJson<T>(key: string, fallback: T): T {
  try {
    const raw = window.localStorage.getItem(key);
    return raw === null ? fallback : (JSON.parse(raw) as T);
  } catch {
    return fallback;
  }
}

export function writeJson(key: string, value: unknown): void {
  try {
    if (value === undefined || value === null) window.localStorage.removeItem(key);
    else window.localStorage.setItem(key, JSON.stringify(value));
  } catch {
    // Storage is a convenience here; the app still works for this visit.
  }
}

/**
 * Removes every key that starts with one of the prefixes: what one signed-in user left in this browser (their
 * customer id, and what older versions kept), so the next user of the browser does not see it.
 */
export function removeByPrefix(...prefixes: string[]): void {
  try {
    const storage = window.localStorage;
    const doomed: string[] = [];
    for (let index = 0; index < storage.length; index++) {
      const key = storage.key(index);
      if (key !== null && prefixes.some((prefix) => key.startsWith(prefix))) doomed.push(key);
    }
    for (const key of doomed) storage.removeItem(key);
  } catch {
    // Storage unavailable: nothing to clear.
  }
}
