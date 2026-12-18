import { describe, expect, it } from "vitest";
import { createDevBus, describeUrl, lineOfPush, lineOfRequest, pickTraceHeaders } from "./devbus";

describe("developer journal", () => {
  it("never keeps Authorization, cookies or other headers", () => {
    const picked = pickTraceHeaders({
      Authorization: "Bearer secret",
      Cookie: "wallet_at=secret",
      "Idempotency-Key": "k1",
      "X-Correlation-Id": "c1",
    });
    expect(picked).toEqual({ "idempotency-key": "k1", "x-correlation-id": "c1" });
    expect(JSON.stringify(picked)).not.toContain("secret");
  });

  it("describes where a call goes", () => {
    expect(describeUrl("/backend/wallet/api/transfers")).toEqual({ via: "gateway", service: "wallet", path: "/wallet/api/transfers" });
    expect(describeUrl("/backend/sandbox/api/messages?to=a")).toEqual({ via: "direct", service: "sandbox", path: "/api/messages?to=a" });
    expect(describeUrl("/api/session/login")).toEqual({ via: "app", service: null, path: "/api/session/login" });
    // A presigned URL: the signature in the query is never shown.
    expect(describeUrl("http://minio:9000/kyc-documents/c1/d1?X-Amz-Signature=abc")).toEqual({
      via: "storage",
      service: "storage",
      path: "minio:9000/kyc-documents/c1/d1",
    });
  });

  it("tags calls and pushes with their line", () => {
    expect(lineOfRequest("kyc", "/kyc/api/customers")).toBe("identity");
    expect(lineOfRequest("wallet", "/wallet/api/wallets/w1/top-ups")).toBe("in");
    expect(lineOfRequest("wallet", "/wallet/api/transfers")).toBe("out");
    expect(lineOfRequest("wallet", "/wallet/api/withdrawals")).toBe("bank");
    expect(lineOfRequest("wallet", "/wallet/api/wallets/w1")).toBe("system");
    expect(lineOfPush("wallet.topped-up")).toBe("in");
    expect(lineOfPush("wallet.transfer-completed")).toBe("out");
    expect(lineOfPush("wallet.withdrawal-completed")).toBe("bank");
    expect(lineOfPush("kyc.customer-verified")).toBe("identity");
    expect(lineOfPush("hello")).toBe("system");
  });

  it("records a call when it starts and completes it with status, time and the response's trace headers", () => {
    let clock = 1000;
    const bus = createDevBus(() => clock);
    const finish = bus.startHttp({ method: "POST", url: "/backend/wallet/api/transfers", headers: { "Idempotency-Key": "k1" } });
    expect(bus.getState().entries[0]).toMatchObject({ status: null, idempotencyKey: "k1", line: "out" });
    clock = 1042;
    finish({ status: 202, headers: new Headers({ "X-Correlation-Id": "corr", "Idempotency-Replayed": "true" }) });
    expect(bus.getState().entries[0]).toMatchObject({ status: 202, durationMs: 42, correlationId: "corr", replayed: true });
  });

  it("keeps the newest first, pauses and clears", () => {
    const bus = createDevBus();
    bus.recordPush({ type: "wallet.topped-up", walletId: "w1", topUpId: "t1", eventId: "e1" });
    bus.recordSocket("open", "ws://localhost:18090/realtime/ws?walletId=w1");
    expect(bus.getState().entries.map((entry) => entry.kind)).toEqual(["socket", "push"]);
    expect(bus.getState().entries[0]).toMatchObject({ path: "localhost:18090/realtime/ws" });
    expect(bus.getState().entries[1]).toMatchObject({ ids: [{ name: "walletId", value: "w1" }, { name: "topUpId", value: "t1" }, { name: "eventId", value: "e1" }] });
    bus.setPaused(true);
    bus.recordPush({ type: "hello" });
    expect(bus.getState().entries).toHaveLength(2);
    bus.clear();
    expect(bus.getState().entries).toEqual([]);
  });
});
