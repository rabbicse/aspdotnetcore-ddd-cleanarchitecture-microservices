import { describe, expect, it } from "vitest";
import { createHttpClient } from "./http";
import { customerAddress, normalizeMessages, sandboxApi } from "./sandbox";
import { json, stubFetch } from "./test-fetch";

describe("sandbox", () => {
  it("asks for the customer's derived address", async () => {
    const stub = stubFetch(json(200, []));
    await sandboxApi(createHttpClient(stub.fetch)).listMessages(customerAddress("c1"));
    expect(stub.calls[0].url).toBe("/backend/sandbox/api/messages?to=customer-c1%40wallet.example");
  });

  it("reads a plain array or a wrapped list, newest first", () => {
    const older = { id: "m1", subject: "Welcome", body: "Hi", sentAt: "2026-12-16T09:00:00Z" };
    const newer = { id: "m2", subject: "Topped up", text: "৳10.00", createdAt: "2026-12-16T10:00:00Z" };
    const expected = [
      { id: "m2", subject: "Topped up", body: "৳10.00", sentAt: "2026-12-16T10:00:00Z" },
      { id: "m1", subject: "Welcome", body: "Hi", sentAt: "2026-12-16T09:00:00Z" },
    ];
    expect(normalizeMessages([older, newer])).toEqual(expected);
    expect(normalizeMessages({ items: [older, newer] })).toEqual(expected);
    expect(normalizeMessages({ messages: [older, newer] })).toEqual(expected);
  });

  it("tolerates anything else", () => {
    expect(normalizeMessages(null)).toEqual([]);
    expect(normalizeMessages("nope")).toEqual([]);
    expect(normalizeMessages([1, {}])).toEqual([{ id: "0", subject: "(no subject)", body: "", sentAt: null }]);
  });
});
