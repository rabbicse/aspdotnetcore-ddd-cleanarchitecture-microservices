import { describe, expect, it } from "vitest";
import { appendPage, hasMore, historyMaxLimit, historyPageSize, mergeReload, nextLimit, reloadLimit, settledIds } from "./history";

interface Item {
  id: string;
  final?: boolean;
}

const items = (from: number, count: number): Item[] => Array.from({ length: count }, (_, index) => ({ id: `i${from + index}` }));
const idOf = (item: Item) => item.id;

describe("history paging", () => {
  it("expects more after a full page", () => {
    expect(hasMore(50, 50, true)).toBe(true);
    expect(hasMore(49, 50, true)).toBe(false);
    expect(hasMore(0, 50, false)).toBe(false);
  });

  it("stops the ledger at the API's maximum limit", () => {
    expect(hasMore(450, 450, false)).toBe(true);
    expect(hasMore(500, 500, false)).toBe(false);
    expect(hasMore(500, 500, true)).toBe(true); // offset lists go on past 500
  });

  it("raises the ledger's limit a page at a time, up to 500", () => {
    expect(nextLimit(50)).toBe(100);
    expect(nextLimit(480)).toBe(historyMaxLimit);
  });

  it("reloads as many as are shown, at least one page and at most 500", () => {
    expect(reloadLimit(0)).toBe(historyPageSize);
    expect(reloadLimit(120)).toBe(120);
    expect(reloadLimit(900)).toBe(historyMaxLimit);
  });

  it("appends an older page without the items already shown", () => {
    const current = items(0, 50);
    // A new transfer arrived meanwhile: the next page starts with the last one shown.
    const next = appendPage(current, items(49, 50), idOf);
    expect(next.items).toHaveLength(99);
    expect(new Set(next.items.map(idOf)).size).toBe(99);
    expect(next.hasMore).toBe(true);
    expect(appendPage(current, items(50, 10), idOf).hasMore).toBe(false);
  });

  it("replaces what is shown with a reload, keeping items beyond its limit", () => {
    expect(mergeReload(items(0, 3), items(0, 4), 50, idOf, true)).toEqual({ items: items(0, 4), hasMore: false });
    const deep = items(0, 600);
    const merged = mergeReload(deep, [{ id: "new" }, ...items(0, 499)], 500, idOf, true);
    expect(merged.items).toHaveLength(601);
    expect(merged.items[0].id).toBe("new");
    expect(merged.hasMore).toBe(true);
  });

  it("finds the operations that just ended", () => {
    const pending = (item: Item) => !item.final;
    const before = [{ id: "a" }, { id: "b" }, { id: "c", final: true }];
    const after = [{ id: "a", final: true }, { id: "b" }, { id: "c", final: true }, { id: "d", final: true }];
    expect(settledIds(before, after, idOf, pending)).toEqual(["a"]);
  });
});
