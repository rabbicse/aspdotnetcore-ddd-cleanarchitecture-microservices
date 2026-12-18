"use client";

import { useEffect, useState } from "react";
import { devBus } from "@/lib/devbus";
import {
  buildSocketUrl,
  concerns,
  parsePush,
  reconnectDelayMs,
  socketProtocols,
  type RealtimeConfig,
} from "@/lib/realtime";

export interface Realtime {
  /** True while the socket is open: the page can poll less often. */
  live: boolean;
  /** Counts the pushes that concern the target (and every (re)connect); re-read the page's data when it changes. */
  pushes: number;
}

/**
 * Live updates for one wallet or customer from the Realtime service. Asks /api/realtime where to connect (and, signed
 * in through Chabi, for the access token), opens the WebSocket and reconnects with backoff when it drops: on a network
 * error, a server restart, or when the token expires (the server closes the socket; the next attempt gets a fresh
 * token). Polling stays as the fallback, so a page works the same without the service.
 */
export function useRealtime(target: { walletId?: string | null; customerId?: string | null }): Realtime {
  const [live, setLive] = useState(false);
  const [pushes, setPushes] = useState(0);
  const walletId = target.walletId ?? null;
  const customerId = target.customerId ?? null;

  useEffect(() => {
    if (!walletId && !customerId) return;
    let stopped = false;
    let socket: WebSocket | null = null;
    let timer: ReturnType<typeof setTimeout> | undefined;
    let attempt = 0;

    const retry = () => {
      if (stopped) return;
      timer = setTimeout(connect, reconnectDelayMs(attempt++));
    };

    async function connect() {
      let config: RealtimeConfig;
      // Journalled (path and status only: the answer holds the access token for the handshake).
      const journal = devBus.startHttp({ method: "GET", url: "/api/realtime" });
      try {
        const response = await fetch("/api/realtime", { cache: "no-store" });
        journal(response);
        if (!response.ok) return retry(); // signed out, or the server is busy
        config = (await response.json()) as RealtimeConfig;
      } catch {
        journal(null);
        return retry();
      }
      if (stopped || !config.url) return; // live updates are off: polling only

      const url = buildSocketUrl(config.url, window.location.href, { walletId, customerId }, config.token !== null);
      const opened = new WebSocket(url, socketProtocols(config.token));
      socket = opened;
      // The developer panel's journal: socket open and close (host and path only) and every push that concerns us.
      opened.onopen = () => devBus.recordSocket("open", url);
      opened.onmessage = (message) => {
        const push = parsePush(message.data);
        if (!push || !concerns(push, { walletId, customerId })) return;
        devBus.recordPush({ ...push });
        if (push.type === "hello") {
          attempt = 0;
          setLive(true);
          devBus.setRealtime("live");
        }
        setPushes((count) => count + 1);
      };
      opened.onclose = () => {
        devBus.recordSocket("closed", url);
        devBus.setRealtime("polling");
        socket = null;
        setLive(false);
        retry();
      };
    }

    void connect();
    return () => {
      stopped = true;
      clearTimeout(timer);
      socket?.close(1000);
      devBus.setRealtime("polling");
      setLive(false);
    };
  }, [walletId, customerId]);

  return { live, pushes };
}
