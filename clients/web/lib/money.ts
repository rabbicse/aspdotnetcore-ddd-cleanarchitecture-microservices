/**
 * Money in the wallet is an integer number of poisha (minor units, 100 poisha = 1 taka) in one currency, BDT.
 * The backend sends and accepts minor units; people read and type taka. These two functions are the only
 * place the two meet.
 */

export const CURRENCY = "BDT";
export const MINOR_PER_MAJOR = 100;

const grouping = new Intl.NumberFormat("en-US", { maximumFractionDigits: 0 });

/** 123450 → "৳1,234.50"; -500 → "-৳5.00". */
export function formatMoney(minor: number): string {
  if (!Number.isSafeInteger(minor)) {
    throw new RangeError(`Not a whole number of minor units: ${minor}`);
  }
  const sign = minor < 0 ? "-" : "";
  const absolute = Math.abs(minor);
  const major = Math.trunc(absolute / MINOR_PER_MAJOR);
  const fraction = absolute % MINOR_PER_MAJOR;
  // Format the integer and fraction parts separately: dividing by 100 in floating point would round
  // large balances.
  const text = `${grouping.format(major)}.${String(fraction).padStart(2, "0")}`;
  return `${sign}৳${text}`;
}

export type ParsedAmount = { ok: true; minor: number } | { ok: false; error: string };

/**
 * Reads an amount typed in taka ("1,234.5", "৳ 20", "0.75") into minor units, without floating point.
 * Only positive amounts with at most two decimals are accepted.
 */
export function parseTaka(input: string): ParsedAmount {
  const text = input.trim().replace(/^৳\s*/, "").replace(/,/g, "");
  if (text === "") return { ok: false, error: "Enter an amount." };

  const match = /^(\d+)(?:\.(\d{0,2}))?$/.exec(text);
  if (!match) {
    return /^\d*\.\d{3,}$/.test(text)
      ? { ok: false, error: "Use at most two decimals (poisha)." }
      : { ok: false, error: "Enter an amount in taka, like 250 or 99.50." };
  }

  const [, whole, decimals = ""] = match;
  const minor = Number(whole) * MINOR_PER_MAJOR + Number(decimals.padEnd(2, "0"));
  if (!Number.isSafeInteger(minor)) return { ok: false, error: "That amount is too large." };
  if (minor <= 0) return { ok: false, error: "The amount must be more than zero." };
  return { ok: true, minor };
}
