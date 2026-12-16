import { describe, expect, it } from "vitest";
import { ApiError } from "./api/http";
import { IdempotencyKeys, sendIdempotent } from "./idempotency";

function sequentialKeys() {
  let next = 0;
  return new IdempotencyKeys(() => `key-${++next}`);
}

describe("IdempotencyKeys", () => {
  it("reuses the key for the same request until the attempt settles", () => {
    const keys = sequentialKeys();
    expect(keys.keyFor("top-up", "a")).toBe("key-1");
    expect(keys.keyFor("top-up", "a")).toBe("key-1");
    keys.settle("top-up");
    expect(keys.keyFor("top-up", "a")).toBe("key-2");
  });

  it("starts a new attempt when the request changes", () => {
    const keys = sequentialKeys();
    expect(keys.keyFor("top-up", "a")).toBe("key-1");
    expect(keys.keyFor("top-up", "b")).toBe("key-2");
  });

  it("keeps operations apart", () => {
    const keys = sequentialKeys();
    expect(keys.keyFor("top-up", "a")).toBe("key-1");
    expect(keys.keyFor("transfer", "a")).toBe("key-2");
    expect(keys.keyFor("top-up", "a")).toBe("key-1");
  });

  it("uses random UUIDs by default", () => {
    const key = new IdempotencyKeys().keyFor("top-up", "a");
    expect(key).toMatch(/^[0-9a-f]{8}-[0-9a-f]{4}-4[0-9a-f]{3}-[89ab][0-9a-f]{3}-[0-9a-f]{12}$/);
  });
});

describe("sendIdempotent", () => {
  const body = { walletId: "w1", amount: 1000 };

  it("sends a fresh key per successful attempt", async () => {
    const keys = sequentialKeys();
    const sent: string[] = [];
    await sendIdempotent(keys, "top-up", body, async (key) => sent.push(key));
    await sendIdempotent(keys, "top-up", body, async (key) => sent.push(key));
    expect(sent).toEqual(["key-1", "key-2"]);
  });

  it.each([0, 500, 503, 408, 429])("re-sends the same key after an unknown outcome (%i)", async (status) => {
    const keys = sequentialKeys();
    const sent: string[] = [];
    await expect(
      sendIdempotent(keys, "top-up", body, async (key) => {
        sent.push(key);
        throw new ApiError(status, {});
      }),
    ).rejects.toBeInstanceOf(ApiError);
    expect(keys.hasPending("top-up")).toBe(true);

    await sendIdempotent(keys, "top-up", body, async (key) => sent.push(key));
    expect(sent).toEqual(["key-1", "key-1"]);
    expect(keys.hasPending("top-up")).toBe(false);
  });

  it.each([400, 409, 422])("starts over after a definite refusal (%i)", async (status) => {
    const keys = sequentialKeys();
    const sent: string[] = [];
    await expect(
      sendIdempotent(keys, "transfer", body, async (key) => {
        sent.push(key);
        throw new ApiError(status, {});
      }),
    ).rejects.toBeInstanceOf(ApiError);

    await sendIdempotent(keys, "transfer", body, async (key) => sent.push(key));
    expect(sent).toEqual(["key-1", "key-2"]);
  });

  it("uses a new key when the retry changes the amount", async () => {
    const keys = sequentialKeys();
    const sent: string[] = [];
    await sendIdempotent(keys, "top-up", body, async (key) => {
      sent.push(key);
      throw new ApiError(0, {});
    }).catch(() => undefined);
    await sendIdempotent(keys, "top-up", { ...body, amount: 2000 }, async (key) => sent.push(key));
    expect(sent).toEqual(["key-1", "key-2"]);
  });
});
