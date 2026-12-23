import { readFileSync } from "node:fs";
import { describe, expect, it } from "vitest";
import { parseTheme, themeColors, themeCookieValue } from "./theme";

describe("theme choice", () => {
  it("falls back to the system for anything it does not know", () => {
    expect(parseTheme(undefined)).toBe("system");
    expect(parseTheme("")).toBe("system");
    expect(parseTheme("sepia")).toBe("system");
    expect(parseTheme("light")).toBe("light");
    expect(parseTheme("dark")).toBe("dark");
  });

  it("stores a choice for a year and deletes the cookie for system", () => {
    expect(themeCookieValue("dark")).toContain("wallet-theme=dark; path=/; max-age=31536000");
    expect(themeCookieValue("system")).toContain("max-age=0");
  });
});

/** Every text and stroke pair of both themes, read from the stylesheet itself (WCAG 2.2 AA). */
describe("contrast of both themes", () => {
  const css = readFileSync(new URL("../app/globals.css", import.meta.url), "utf8");
  const pairs = new Map([...css.matchAll(/--([\w-]+): light-dark\((#[0-9a-f]{6}), (#[0-9a-f]{6})\)/g)].map((m) => [m[1], [m[2], m[3]]]));
  const white = ["#ffffff", "#ffffff"];
  const color = (name: string, side: number) => {
    const pair = name === "shell-strong" ? white : pairs.get(name);
    if (!pair) throw new Error(`No light-dark() pair for --${name}`);
    return pair[side];
  };
  const luminance = (hex: string) => {
    const [r, g, b] = [1, 3, 5].map((at) => parseInt(hex.slice(at, at + 2), 16) / 255).map((v) => (v <= 0.03928 ? v / 12.92 : ((v + 0.055) / 1.055) ** 2.4));
    return 0.2126 * r + 0.7152 * g + 0.0722 * b;
  };
  const ratio = (a: string, b: string) => {
    const [high, low] = [luminance(a), luminance(b)].sort((x, y) => y - x);
    return (high + 0.05) / (low + 0.05);
  };

  const grounds = ["page", "wash-1", "wash-2", "card", "raised", "field"];
  const text: [string, string][] = [
    ...grounds.flatMap((ground) => ["fg", "fg-2", "fg-3"].map((ink): [string, string] => [ink, ground])),
    ...["in", "out", "bank", "id"].flatMap((m): [string, string][] => [
      [`${m}-text`, "card"],
      [`${m}-text`, "raised"],
      [`${m}-tile-fg`, `${m}-tile-1`],
      [`${m}-tile-fg`, `${m}-tile-2`],
    ]),
    ["alert-text", "card"],
    ["alert-text", "alert-ground"],
    ["done-text", "done-ground"],
    ["wait-text", "wait-ground"],
    ["on-action", "action-1"],
    ["on-action", "action-2"],
    ["balance-fg", "balance-1"],
    ["balance-fg", "balance-2"],
    ["balance-fg", "balance-3"],
    ["shell-fg", "shell-1"],
    ["shell-fg", "shell-2"],
    ["shell-on-fg", "shell-on-1"],
    ["shell-on-fg", "shell-on-2"],
    ["tab-on-fg", "tab-on"],
  ];
  const strokes: [string, string][] = [
    ...["in", "out", "bank", "id"].flatMap((m): [string, string][] => [
      [`${m}-line`, "card"],
      [`${m}-chip-fg`, `${m}-chip-1`],
      [`${m}-chip-fg`, `${m}-chip-2`],
    ]),
    ["alert", "card"],
    ["edge", "card"],
    ["edge", "field"],
    // A focused field's border and outline (DESIGN.md: fields focus in the action colour on both clients).
    ["action", "field"],
    ["action", "page"],
  ];

  it.each([
    ["light", 0],
    ["dark", 1],
  ])("%s: text is at least 4.5:1, strokes and icons 3:1", (_, side) => {
    const low = [
      ...text.filter(([a, b]) => ratio(color(a, side), color(b, side)) < 4.5),
      ...strokes.filter(([a, b]) => ratio(color(a, side), color(b, side)) < 3),
    ].map(([a, b]) => `${a} on ${b}: ${ratio(color(a, side), color(b, side)).toFixed(2)}`);
    expect(low).toEqual([]);
  });

  it("gives the browser's chrome the shell colour", () => {
    expect([themeColors.light, themeColors.dark]).toEqual(pairs.get("shell-1"));
  });
});
