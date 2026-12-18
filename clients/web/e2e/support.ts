import { test as base, expect, type Browser, type BrowserContext, type Page } from "@playwright/test";

/**
 * Shared steps of the browser end-to-end tests. Everything goes through the UI, the way a customer would: the pages
 * reach KYC, Wallet and the rest through the web app's /backend proxy and the gateway. Only accessible locators
 * (roles, labels, text).
 */

/** Set to "chabi" for a stack with the identity overlay: auth.spec.ts runs, the demo-customer specs skip. */
export const authMode = (process.env.E2E_AUTH_MODE ?? "none").trim().toLowerCase() === "chabi" ? "chabi" : "none";

/**
 * Skips every test when E2E_WEB_URL is unset (no stack to run against), like the repository's other E2E suites. These
 * specs play customers through the header's demo-customer picker (AUTH_MODE=none), so they also skip on a Chabi stack
 * (E2E_AUTH_MODE=chabi), where auth.spec.ts runs instead.
 */
export const test = base.extend<{ requireStack: void }>({
  requireStack: [
    async ({ baseURL }, use, testInfo) => {
      testInfo.skip(!baseURL, "E2E_WEB_URL is not set: no stack to test against");
      testInfo.skip(authMode === "chabi", "E2E_AUTH_MODE=chabi: these specs need AUTH_MODE=none (demo customers)");
      await use();
    },
    { auto: true },
  ],
});

export { expect };

// How long to wait for the eventually consistent parts; the same budgets as tests/Storyline.EndToEndTests.
export const patience = {
  onboarding: 120_000, // register → projected → screened → verified → wallet opened
  saga: 60_000, // a transfer or a top-up through Screening / Partners
  payout: 240_000, // Payout retries the fake bank with backoff; a lost answer waits 30 s before it is asked again
  email: 90_000,
} as const;

/** Unique to this run (and worker), so reruns against a long-lived stack never collide. */
export function uniqueSuffix(): string {
  return Math.random().toString(36).slice(2, 8);
}

/** A last name unique to the run: letters only, so it passes KYC's name rules and never looks like a sanctioned name. */
export function uniqueLastName(base: string): string {
  const letters = uniqueSuffix().replace(/[^a-z]/g, "").padEnd(4, "x");
  return `${base}${letters.charAt(0).toUpperCase()}${letters.slice(1)}`;
}

export const uuidPattern = /^[0-9a-f]{8}-[0-9a-f]{4}-[0-9a-f]{4}-[0-9a-f]{4}-[0-9a-f]{12}$/i;

/** "৳1,234.50" (or "-৳0.29") → minor units. */
export function parseTaka(text: string): number {
  const match = /(-?)৳([\d,]+)\.(\d{2})/.exec(text);
  if (!match) throw new Error(`Not an amount: ${text}`);
  const minor = Number(match[2].replace(/,/g, "")) * 100 + Number(match[3]);
  return match[1] === "-" ? -minor : minor;
}

/** Minor units → the text the UI shows and accepts, without the currency sign: 123456 → "1,234.56". */
export function taka(minor: number): string {
  const major = Math.trunc(minor / 100).toLocaleString("en-US");
  return `${major}.${String(minor % 100).padStart(2, "0")}`;
}

export interface Customer {
  context: BrowserContext;
  page: Page;
  id: string;
  name: string;
}

/** A customer in a browser context of their own (their own localStorage, so their own "Acting as"). */
export async function newCustomerPage(browser: Browser): Promise<{ context: BrowserContext; page: Page }> {
  const context = await browser.newContext();
  const page = await context.newPage();
  return { context, page };
}

/**
 * Registers on /onboarding and waits until KYC's read side has the record, then returns the customer id shown on
 * the page.
 */
export async function register(page: Page, firstName: string, lastName: string): Promise<string> {
  await page.goto("/onboarding");
  await expect(page.getByRole("heading", { name: "Onboarding", level: 1 })).toBeVisible();
  await page.getByLabel("First name").fill(firstName);
  await page.getByLabel("Last name").fill(lastName);
  await page.getByLabel("Date of birth").fill("1990-04-12");
  await page.getByRole("button", { name: "Register", exact: true }).click();

  await expect(page.getByRole("heading", { name: "KYC status" })).toBeVisible({ timeout: patience.saga });
  const id = page.getByRole("main").getByText(uuidPattern);
  await expect(id).toBeVisible({ timeout: patience.onboarding });
  await expect(page.getByRole("main").getByText(`${firstName} ${lastName}`, { exact: true })).toBeVisible();
  return (await id.innerText()).trim();
}

/** Waits on /onboarding for Screening's decision as KYC shows it. */
export async function expectKycDecision(page: Page, decision: "Verified" | "Rejected"): Promise<void> {
  const notice =
    decision === "Verified"
      ? page.getByRole("status").filter({ hasText: "Your wallet opens in a moment" })
      : page.getByRole("alert").filter({ hasText: "Rejected" });
  await expect(notice).toBeVisible({ timeout: patience.onboarding });
}

/** Opens /wallet and waits for the wallet to be open (the balance cards show). */
export async function openWallet(page: Page): Promise<void> {
  await page.goto("/wallet");
  await expect(balanceRegion(page)).toBeVisible({ timeout: patience.onboarding });
}

/** A verified customer with an open wallet, in a context of their own; the page is left on /wallet. */
export async function onboardVerified(browser: Browser, firstName: string, lastNameBase: string): Promise<Customer> {
  const { context, page } = await newCustomerPage(browser);
  const lastName = uniqueLastName(lastNameBase);
  const id = await register(page, firstName, lastName);
  await expectKycDecision(page, "Verified");
  await openWallet(page);
  return { context, page, id, name: `${firstName} ${lastName}` };
}

export const balanceRegion = (page: Page) => page.getByRole("region", { name: "Balance", exact: true });

export interface Balances {
  available: number;
  balance: number;
  held: number;
}

/** The three figures of the wallet screen's balance cards, in minor units. */
export async function readBalances(page: Page): Promise<Balances> {
  const text = await balanceRegion(page).innerText();
  const amount = (label: RegExp) => {
    const match = label.exec(text);
    if (!match) throw new Error(`No ${label} in the balance cards: ${text}`);
    return parseTaka(match[1]);
  };
  return {
    available: amount(/Available balance\s+(-?৳[\d,]+\.\d{2})/),
    balance: amount(/(?:^|\n)\s*Balance\s+(-?৳[\d,]+\.\d{2})/),
    held: amount(/On hold\s+(-?৳[\d,]+\.\d{2})/),
  };
}

/**
 * Waits until the balance cards show `expected`. With `reload`, reloads /wallet between reads (for a page that did
 * not start the change itself and would otherwise wait for its next poll or push).
 */
export async function expectBalances(
  page: Page,
  expected: Partial<Balances>,
  { timeout = patience.saga, reload = false }: { timeout?: number; reload?: boolean } = {},
): Promise<void> {
  await expect(async () => {
    if (reload) await openWallet(page);
    const current = await readBalances(page);
    expect(current).toMatchObject(expected);
  }).toPass({ timeout, intervals: [1_000, 2_000, 3_000] });
}

export async function chooseTab(page: Page, name: "Top up" | "Send" | "Withdraw"): Promise<void> {
  await page.getByRole("tablist", { name: "Move money" }).getByRole("tab", { name }).click();
  await expect(page.getByRole("tab", { name })).toHaveAttribute("aria-selected", "true");
}

/** Tops up through the form and waits for the card gateway's answer and the credit. */
export async function topUp(page: Page, minor: number): Promise<void> {
  const before = await readBalances(page);
  await chooseTab(page, "Top up");
  const panel = page.getByRole("tabpanel");
  await panel.getByLabel("Amount (৳)").fill(taka(minor));
  await panel.getByRole("button", { name: "Top up" }).click();
  await expect(panel.getByRole("status").filter({ hasText: /Topped up|Still processing/ })).toBeVisible({
    timeout: patience.saga,
  });
  await expectBalances(page, { balance: before.balance + minor, available: before.available + minor });
}

/** The row of an operation in the wallet screen's Transfers ("Transfer sent" / "Transfer received") or Withdrawals list. */
export function operationRow(page: Page, kind: "Transfer" | "Withdrawal", minor: number) {
  return page
    .getByRole("listitem")
    .filter({ hasText: kind })
    .filter({ hasText: `৳${taka(minor)}` });
}

/** Waits for an email on /notifications (the message sandbox) whose subject matches. */
export async function expectEmail(page: Page, subject: string | RegExp): Promise<void> {
  await page.goto("/notifications");
  await expect(page.getByRole("heading", { name: "Notifications", level: 1 })).toBeVisible();
  await expect(async () => {
    await page.getByRole("button", { name: "Refresh" }).click();
    await expect(page.getByRole("heading", { level: 3, name: subject })).toBeVisible({ timeout: 3_000 });
  }).toPass({ timeout: patience.email, intervals: [2_000, 3_000, 5_000] });
}
