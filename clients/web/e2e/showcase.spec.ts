import path from "node:path";
import { test as base, type Locator, type Page } from "@playwright/test";
import { TotpDevice } from "./totp";
import {
  authMode,
  chooseTab,
  expect,
  expectBalances,
  expectKycDecision,
  operationRow,
  patience,
  readBalances,
  register,
  taka,
  topUp,
} from "./support";

/**
 * Not a test: plays the six wallet cases with fictional demo customers on a fresh AUTH_MODE=none stack and saves the
 * README screenshots (docs/screenshots/web); with E2E_AUTH_MODE=chabi (identity overlay) it captures sign-in, the
 * Security page's authenticator enrolment and the two-step sign-in instead. Runs only when SHOWCASE_DIR names the
 * output folder (and E2E_WEB_URL the web app), so CI and `npm run test:e2e` skip it:
 *
 *   SHOWCASE_DIR=../../docs/screenshots/web E2E_WEB_URL=http://localhost:13080 npx playwright test e2e/showcase.spec.ts
 */
const outDir = process.env.SHOWCASE_DIR;

const test = base.extend({});
test.use({ viewport: { width: 1280, height: 860 }, colorScheme: "light" });

async function shot(target: Page | Locator, name: string, fullPage = false): Promise<void> {
  const file = path.resolve(outDir!, `${name}.png`);
  if ("goto" in target) await target.screenshot({ path: file, fullPage, animations: "disabled" });
  else await target.screenshot({ path: file, animations: "disabled" });
}

/** The card around a tab panel or a list: the closest ancestor with the card's border. */
const card = (inner: Locator) => inner.locator("xpath=ancestor::*[contains(@class,'rounded-2xl')][1]");

async function actAs(page: Page, name: string): Promise<void> {
  await page.getByLabel("Acting as").selectOption({ label: name });
}

test("showcase: README screenshots of the web client", async ({ page, baseURL }) => {
  test.skip(!outDir || !baseURL, "SHOWCASE_DIR and E2E_WEB_URL are not set");
  test.skip(authMode === "chabi", "E2E_AUTH_MODE=chabi: the Chabi screenshots run instead");
  test.setTimeout(15 * 60_000);

  // The recipient first, so the sender's Send form can pick them from this browser's demo customers.
  await register(page, "Tanvir", "Hasan");
  await expectKycDecision(page, "Verified");

  // Case 1: onboarding, captured on the way.
  await page.getByLabel("Acting as").selectOption("new");
  await expect(page.getByLabel("First name")).toBeVisible();
  await page.getByLabel("First name").fill("Ayesha");
  await page.getByLabel("Last name").fill("Rahman");
  await page.getByLabel("Date of birth").fill("1994-07-21");
  await shot(page, "01-onboarding");
  await page.getByRole("button", { name: "Register", exact: true }).click();
  await expect(page.getByRole("heading", { name: "KYC status" })).toBeVisible({ timeout: patience.saga });
  // Screening usually decides within a second or two; stop screening-worker for a while to be sure of this one.
  const pending = page.getByText("Being screened");
  if (await pending.isVisible({ timeout: 20_000 }).catch(() => false)) await shot(page, "02-kyc-pending");
  await expectKycDecision(page, "Verified");
  await shot(page, "03-kyc-verified");

  await page.goto("/wallet");
  await expect(page.getByRole("region", { name: "Balance", exact: true })).toBeVisible({ timeout: patience.onboarding });

  // Case 3: top-ups.
  await chooseTab(page, "Top up");
  await page.getByRole("tabpanel").getByLabel("Amount (৳)").fill(taka(8_000_000));
  await shot(card(page.getByRole("tabpanel")), "07-top-up");
  await page.getByRole("tabpanel").getByLabel("Amount (৳)").fill("");
  await topUp(page, 8_000_000);
  await topUp(page, 150_000);

  // Case 4: a transfer screening clears.
  await chooseTab(page, "Send");
  let panel = page.getByRole("tabpanel");
  await panel.getByLabel("Recipient", { exact: true }).selectOption({ label: "Tanvir Hasan" });
  await panel.getByLabel("Amount (৳)").fill(taka(250_000));
  await shot(card(panel), "08-transfer");
  await panel.getByRole("button", { name: "Send" }).click();
  await expect(operationRow(page, "Transfer", 250_000).getByText("Completed", { exact: true })).toBeVisible({
    timeout: patience.saga,
  });

  // Case 5: a transfer over the limit, rejected, hold released.
  await chooseTab(page, "Send");
  panel = page.getByRole("tabpanel");
  await panel.getByLabel("Recipient", { exact: true }).selectOption({ label: "Tanvir Hasan" });
  await panel.getByLabel("Amount (৳)").fill(taka(5_200_000));
  await panel.getByRole("button", { name: "Send" }).click();
  await expect(operationRow(page, "Transfer", 5_200_000).getByText("Rejected", { exact: true })).toBeVisible({
    timeout: patience.saga,
  });

  // Case 6: a withdrawal the bank accepts, and one it keeps failing on first (retried with backoff).
  await chooseTab(page, "Withdraw");
  panel = page.getByRole("tabpanel");
  await panel.getByLabel("Bank account reference").fill("OK-DBBL-0042");
  await panel.getByLabel("Amount (৳)").fill(taka(1_200_000));
  await shot(card(panel), "09-withdrawal");
  await panel.getByRole("button", { name: "Withdraw" }).click();
  await expect(operationRow(page, "Withdrawal", 1_200_000).getByText("Completed", { exact: true })).toBeVisible({
    timeout: patience.payout,
  });
  await chooseTab(page, "Withdraw");
  panel = page.getByRole("tabpanel");
  await panel.getByLabel("Bank account reference").fill("FAIL-BRAC-0007");
  await panel.getByLabel("Amount (৳)").fill(taka(300_000));
  await panel.getByRole("button", { name: "Withdraw" }).click();
  await expect(operationRow(page, "Withdrawal", 300_000).getByText(/Failed|Rejected/)).toBeVisible({
    timeout: patience.payout,
  });

  const balances = await readBalances(page);
  await expectBalances(page, { held: 0, balance: balances.balance }, { reload: true });
  await chooseTab(page, "Top up");
  await page.mouse.move(0, 0);
  await shot(page, "06-wallet");
  await shot(card(page.getByRole("list", { name: "Transfers" })).locator("xpath=.."), "10-history");
  await shot(card(page.getByRole("table", { name: "Ledger entries, newest first" })), "11-ledger");
  await shot(page, "12-wallet-full", true);

  await page.goto("/");
  await expect(page.getByText("Verified").first()).toBeVisible({ timeout: patience.saga });
  await page.waitForTimeout(1_500);
  await shot(page, "05-overview");

  await page.goto("/notifications");
  await expect(page.getByRole("heading", { level: 3, name: /^You sent/ })).toBeVisible({ timeout: patience.email });
  await page.waitForTimeout(3_000);
  await shot(page, "13-notifications");

  // Case 2: a sanctioned name, rejected by Screening.
  await page.getByLabel("Acting as").selectOption("new");
  await page.getByLabel("First name").fill("Ivan");
  await page.getByLabel("Last name").fill("Sanctioned");
  await page.getByLabel("Date of birth").fill("1971-02-03");
  await page.getByRole("button", { name: "Register", exact: true }).click();
  await expectKycDecision(page, "Rejected");
  await shot(page, "04-kyc-rejected");

  await actAs(page, "Ayesha Rahman");
  await page.goto("/operator");
  await expect(page.getByRole("main").getByText("Ivan Sanctioned")).toBeVisible({ timeout: patience.saga });
  await page.waitForTimeout(1_500);
  await shot(page, "14-operator");
});

test("showcase: README screenshots of Chabi sign-in", async ({ page, baseURL }) => {
  test.skip(!outDir || !baseURL || authMode !== "chabi", "SHOWCASE_DIR, E2E_WEB_URL and E2E_AUTH_MODE=chabi are not set");
  test.setTimeout(5 * 60_000);
  const account = { name: "Nadia Karim", email: "nadia.karim@wallet.example", password: "Showcase-Passw0rd-2026" };
  const signedIn = () => expect(page.getByRole("banner").getByRole("button", { name: "Sign out" })).toBeVisible();

  await page.goto("/sign-in");
  await expect(page.getByRole("heading", { name: "Sign in", level: 1 })).toBeVisible();
  await page.getByLabel("Email").fill(account.email);
  await page.mouse.move(0, 0);
  await shot(page, "15-sign-in");

  await page.getByRole("button", { name: "Create an account" }).click();
  await page.getByLabel("Name").fill(account.name);
  await page.getByLabel("Email").fill(account.email);
  await page.getByLabel("Password").fill(account.password);
  await page.getByRole("button", { name: "Create account" }).click();
  await signedIn();

  // Two-step sign-in: QR code and setup key, then the recovery codes (shown once).
  await page.goto("/security");
  const section = page.getByRole("region", { name: "Two-step sign-in", exact: true });
  await section.getByLabel("Your password").fill(account.password);
  await section.getByRole("button", { name: "Set up authenticator app" }).click();
  await expect(section.getByRole("img", { name: "QR code for your authenticator app" })).toBeVisible();
  const device = new TotpDevice((await section.getByLabel("Setup key").innerText()).trim());
  await shot(section, "17-security-totp");
  await section.getByLabel("Code from the app").fill(await device.nextCode());
  await section.getByRole("button", { name: "Turn on" }).click();
  await expect(section.getByRole("list", { name: "Recovery codes" })).toBeVisible();
  await section.getByRole("button", { name: "I have saved them" }).click();
  await expect(section.getByText("10 recovery codes left")).toBeVisible();
  await page.mouse.move(0, 0);
  await shot(page, "18-security", true);

  // Password, then the code from the authenticator app.
  await page.getByRole("banner").getByRole("button", { name: "Sign out" }).click();
  await expect(page.getByRole("heading", { name: "Sign in", level: 1 })).toBeVisible();
  await page.getByLabel("Email").fill(account.email);
  await page.getByLabel("Password").fill(account.password);
  await page.getByRole("button", { name: "Sign in", exact: true }).click();
  await expect(page.getByRole("heading", { name: "Two-step sign-in", level: 1 })).toBeVisible();
  await page.getByLabel("Authentication code").fill(await device.nextCode());
  await page.mouse.move(0, 0);
  await shot(page, "16-mfa-step");
  await page.getByRole("button", { name: "Verify" }).click();
  await signedIn();
});
