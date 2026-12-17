import { describe, expect, it } from "vitest";
import { formatMoney, parseTaka } from "./money";

describe("formatMoney", () => {
  it.each([
    [0, "৳0.00"],
    [5, "৳0.05"],
    [50, "৳0.50"],
    [123450, "৳1,234.50"],
    [100000000, "৳1,000,000.00"],
    [-500, "-৳5.00"],
  ])("formats %i poisha as %s", (minor, expected) => {
    expect(formatMoney(minor)).toBe(expected);
  });

  it("keeps every poisha of a large balance (no floating-point rounding)", () => {
    expect(formatMoney(9_007_199_254_740_991)).toBe("৳90,071,992,547,409.91");
  });

  it("refuses fractions of a poisha", () => {
    expect(() => formatMoney(1.5)).toThrow(RangeError);
  });
});

describe("parseTaka", () => {
  it.each([
    ["250", 25000],
    ["99.5", 9950],
    ["99.50", 9950],
    ["0.75", 75],
    ["1,234.56", 123456],
    ["৳ 20", 2000],
    ["  7. ", 700],
    ["0.1", 10],
  ])("reads %s as %i poisha", (input, minor) => {
    expect(parseTaka(input)).toEqual({ ok: true, minor });
  });

  it("does not use floating point (0.29 taka is 29 poisha, not 28)", () => {
    expect(parseTaka("0.29")).toEqual({ ok: true, minor: 29 });
    expect(parseTaka("1.13")).toEqual({ ok: true, minor: 113 });
  });

  it.each([
    ["", "Enter an amount."],
    ["0", "The amount must be more than zero."],
    ["0.00", "The amount must be more than zero."],
    ["1.234", "Use at most two decimals (poisha)."],
    ["-5", "Enter an amount in taka, like 250 or 99.50."],
    ["abc", "Enter an amount in taka, like 250 or 99.50."],
    ["1e3", "Enter an amount in taka, like 250 or 99.50."],
    ["99999999999999999", "That amount is too large."],
  ])("rejects %j", (input, error) => {
    expect(parseTaka(input)).toEqual({ ok: false, error });
  });
});
