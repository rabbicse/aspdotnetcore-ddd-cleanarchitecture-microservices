import { describe, expect, it, vi } from "vitest";
import { realtimePublicUrl } from "./server/realtime-config";
import { buildSocketUrl, concerns, parsePush, reconnectDelayMs, socketProtocols } from "./realtime";

const wallet = "1a2b3c4d-0000-4000-8000-00000000000a";
const customer = "6b1d5c1e-8a51-4c43-9d34-3a8f0f1b2c3d";

describe("realtime helpers", () => {
  it("builds the socket URL from an absolute URL or a gateway path", () => {
    expect(buildSocketUrl("ws://localhost:18086/ws", "http://localhost:13080/wallet", { walletId: wallet }, false)).toBe(
      `ws://localhost:18086/ws?walletId=${wallet}`,
    );
    expect(buildSocketUrl("/realtime/ws", "https://wallet.example/wallet", { walletId: wallet }, false)).toBe(
      `wss://wallet.example/realtime/ws?walletId=${wallet}`,
    );
    expect(buildSocketUrl("http://gw:8080/realtime/ws", "http://x/", {}, false)).toBe("ws://gw:8080/realtime/ws");
  });

  it("sends no filters when signed in (the token says whose events)", () => {
    expect(buildSocketUrl("ws://rt/ws", "http://x/", { walletId: wallet, customerId: customer }, true)).toBe("ws://rt/ws");
  });

  it("puts the token in a subprotocol", () => {
    expect(socketProtocols(null)).toEqual(["realtime.v1"]);
    expect(socketProtocols("a.b.c")).toEqual(["realtime.v1", "access_token.a.b.c"]);
  });

  it("backs off from 1 s to 30 s with jitter", () => {
    expect(reconnectDelayMs(0, () => 1)).toBe(1000);
    expect(reconnectDelayMs(0, () => 0)).toBe(500);
    expect(reconnectDelayMs(3, () => 1)).toBe(8000);
    expect(reconnectDelayMs(20, () => 1)).toBe(30_000);
  });

  it("parses pushes and ignores anything else", () => {
    expect(parsePush(`{"type":"wallet.topped-up","walletId":"${wallet}"}`)).toEqual({ type: "wallet.topped-up", walletId: wallet });
    expect(parsePush("not json")).toBeNull();
    expect(parsePush(`{"walletId":"${wallet}"}`)).toBeNull();
    expect(parsePush("null")).toBeNull();
    expect(parsePush(new ArrayBuffer(2))).toBeNull();
  });

  it("knows which pushes concern the page", () => {
    expect(concerns({ type: "hello" }, { walletId: wallet })).toBe(true);
    expect(concerns({ type: "wallet.transfer-completed", recipientWalletId: wallet.toUpperCase() }, { walletId: wallet })).toBe(true);
    expect(concerns({ type: "kyc.customer-verified", customerId: customer }, { customerId: customer })).toBe(true);
    expect(concerns({ type: "wallet.opened", walletId: "other" }, { walletId: wallet })).toBe(false);
    expect(concerns({ type: "wallet.opened", walletId: wallet }, {})).toBe(false);
  });
});

describe("realtime config", () => {
  it("defaults to the gateway's WebSocket route and can be turned off", () => {
    expect(realtimePublicUrl()).toBe("ws://localhost:18090/realtime/ws");
    vi.stubEnv("REALTIME_PUBLIC_URL", "ws://localhost:18086/ws");
    expect(realtimePublicUrl()).toBe("ws://localhost:18086/ws");
    vi.stubEnv("REALTIME_PUBLIC_URL", " /realtime/ws ");
    expect(realtimePublicUrl()).toBe("/realtime/ws");
    vi.stubEnv("REALTIME_PUBLIC_URL", "");
    expect(realtimePublicUrl()).toBeNull();
    vi.unstubAllEnvs();
  });
});
