"use client";

import { useCallback, useEffect, useSyncExternalStore } from "react";
import { devBus, type DevBusState } from "@/lib/devbus";

/** The developer panel's open state, kept in localStorage so it survives reloads; collapsed by default. */
const storageKey = "wallet-web:dev-panel";
const changed = "wallet:dev-panel";

function subscribe(listener: () => void): () => void {
  window.addEventListener("storage", listener);
  window.addEventListener(changed, listener);
  return () => {
    window.removeEventListener("storage", listener);
    window.removeEventListener(changed, listener);
  };
}

function readOpen(): boolean {
  try {
    return window.localStorage.getItem(storageKey) === "open";
  } catch {
    return false;
  }
}

export function setDevPanelOpen(open: boolean): void {
  try {
    if (open) window.localStorage.setItem(storageKey, "open");
    else window.localStorage.removeItem(storageKey);
  } catch {
    // Storage unavailable: the panel still toggles for this page through the event below.
  }
  window.dispatchEvent(new Event(changed));
}

/** Open state, a toggle, and the backtick shortcut (ignored while typing in a field). */
export function useDevPanel(): { open: boolean; toggle: () => void; close: () => void } {
  const open = useSyncExternalStore(subscribe, readOpen, () => false);
  const toggle = useCallback(() => setDevPanelOpen(!readOpen()), []);
  const close = useCallback(() => setDevPanelOpen(false), []);
  return { open, toggle, close };
}

export function useBacktickToggle(toggle: () => void): void {
  useEffect(() => {
    const onKey = (event: KeyboardEvent) => {
      if (event.key !== "`" || event.ctrlKey || event.metaKey || event.altKey) return;
      const target = event.target as HTMLElement | null;
      if (target && (target.isContentEditable || /^(INPUT|TEXTAREA|SELECT)$/.test(target.tagName))) return;
      event.preventDefault();
      toggle();
    };
    window.addEventListener("keydown", onKey);
    return () => window.removeEventListener("keydown", onKey);
  }, [toggle]);
}

/** The journal and the realtime state, live. */
export function useDevBus(): DevBusState {
  return useSyncExternalStore(devBus.subscribe, devBus.getState, devBus.getState);
}

function subscribeClock(listener: () => void): () => void {
  const timer = setInterval(listener, 1000);
  return () => clearInterval(timer);
}

const readClock = () => new Date().toLocaleTimeString(undefined, { hour: "2-digit", minute: "2-digit" });

/** Local time, hh:mm, rendered on the client only. */
export function useLocalTime(): string {
  return useSyncExternalStore(subscribeClock, readClock, () => "--:--");
}
