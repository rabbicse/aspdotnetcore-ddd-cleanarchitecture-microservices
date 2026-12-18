import { describe, expect, it } from "vitest";
import { createHttpClient } from "./http";
import { json, problem, stubFetch } from "./test-fetch";
import { waitForTopUp, walletApi } from "./wallet";

const wallet = {
  walletId: "w1",
  customerId: "c1",
  balance: 10000,
  availableBalance: 7500,
  currency: "BDT",
  version: 3,
  openedOn: "2026-12-16T10:00:00Z",
};

describe("walletApi", () => {
  it("finds a wallet by customer id", async () => {
    const stub = stubFetch(json(200, wallet));
    const found = await walletApi(createHttpClient(stub.fetch)).findWalletByCustomer("c 1");
    expect(stub.calls[0].url).toBe("/backend/wallet/api/wallets?customerId=c%201");
    expect(found).toEqual(wallet);
  });

  it("answers null while the wallet is not open yet (404)", async () => {
    const stub = stubFetch(problem(404, { title: "Not Found", status: 404 }));
    expect(await walletApi(createHttpClient(stub.fetch)).findWalletByCustomer("c1")).toBeNull();
  });

  it("finds the signed-in user's own wallet", async () => {
    const stub = stubFetch(json(200, wallet));
    const found = await walletApi(createHttpClient(stub.fetch)).getMyWallet();
    expect(stub.calls[0].url).toBe("/backend/wallet/api/wallets/me");
    expect(found).toEqual(wallet);
  });

  it("answers null while the user has no wallet yet (404)", async () => {
    const stub = stubFetch(problem(404, { title: "Not Found", status: 404 }));
    expect(await walletApi(createHttpClient(stub.fetch)).getMyWallet()).toBeNull();
  });

  it("requests a top-up with the Idempotency-Key and the amount in minor units (202)", async () => {
    const stub = stubFetch(json(202, { topUpId: "t1", status: "Pending" }));
    const result = await walletApi(createHttpClient(stub.fetch)).topUp("w1", 2500, "key-1");
    expect(stub.calls[0].url).toBe("/backend/wallet/api/wallets/w1/top-ups");
    expect(stub.calls[0].init.method).toBe("POST");
    expect((stub.calls[0].init.headers as Record<string, string>)["Idempotency-Key"]).toBe("key-1");
    expect(stub.calls[0].init.body).toBe('{"amount":2500}');
    expect(result).toEqual({ topUpId: "t1", status: "Pending", replayed: false });
  });

  it("notices a replayed top-up", async () => {
    const stub = stubFetch(json(202, { topUpId: "t1", status: "Pending" }, { "Idempotency-Replayed": "true" }));
    const result = await walletApi(createHttpClient(stub.fetch)).topUp("w1", 2500, "key-1");
    expect(result.replayed).toBe(true);
  });

  it("polls a top-up until the card gateway's answer is applied", async () => {
    const topUp = { topUpId: "t1", walletId: "w1", amount: 2500, currency: "BDT", createdOn: "x", updatedOn: "x" };
    const stub = stubFetch(json(200, { ...topUp, status: "Pending" }), json(200, { ...topUp, status: "Completed" }));
    const api = walletApi(createHttpClient(stub.fetch));
    const done = await waitForTopUp(api, "t1", { sleep: async () => {} });
    expect(done.status).toBe("Completed");
    expect(stub.calls.map((call) => call.url)).toEqual(["/backend/wallet/api/top-ups/t1", "/backend/wallet/api/top-ups/t1"]);
  });

  it("gives up waiting after the timeout and returns the pending top-up", async () => {
    let clock = 0;
    const pending = { topUpId: "t1", walletId: "w1", amount: 2500, currency: "BDT", status: "Pending" as const, createdOn: "x", updatedOn: "x" };
    const api = { getTopUp: async () => pending };
    const result = await waitForTopUp(api, "t1", {
      timeoutMs: 3000,
      intervalMs: 1000,
      now: () => clock,
      sleep: async (ms) => {
        clock += ms;
      },
    });
    expect(result.status).toBe("Pending");
    expect(clock).toBeLessThanOrEqual(3000);
  });

  it("starts a transfer and reads its status", async () => {
    const stub = stubFetch(
      json(202, { transferId: "tr1", status: "Screening" }),
      json(200, { transferId: "tr1", status: "Completed" }),
    );
    const api = walletApi(createHttpClient(stub.fetch));
    const started = await api.createTransfer({ fromWalletId: "w1", toWalletId: "w2", amount: 100 }, "key-2");
    expect(started).toEqual({ transferId: "tr1", status: "Screening" });
    expect(stub.calls[0].url).toBe("/backend/wallet/api/transfers");
    expect(JSON.parse(stub.calls[0].init.body as string)).toEqual({ fromWalletId: "w1", toWalletId: "w2", amount: 100 });
    expect((await api.getTransfer("tr1")).status).toBe("Completed");
    expect(stub.calls[1].url).toBe("/backend/wallet/api/transfers/tr1");
  });

  it("surfaces a 409 (not enough balance) as a definite error", async () => {
    const stub = stubFetch(problem(409, { title: "Conflict", detail: "Not enough available balance." }));
    const error = await walletApi(createHttpClient(stub.fetch))
      .createWithdrawal({ walletId: "w1", amount: 1, bankAccountRef: "ACC-1" }, "key-3")
      .catch((e: unknown) => e);
    expect(error).toMatchObject({ status: 409, retryable: false, message: "Conflict Not enough available balance." });
  });

  it("reads the ledger with a limit", async () => {
    const stub = stubFetch(json(200, []));
    await walletApi(createHttpClient(stub.fetch)).getLedger("w1", 50);
    expect(stub.calls[0].url).toBe("/backend/wallet/api/wallets/w1/ledger?limit=50");
  });
});
