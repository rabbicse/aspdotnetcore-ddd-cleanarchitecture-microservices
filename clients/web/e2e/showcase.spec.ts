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
 * Security page's authenticator enrolment and the two-step sign-in instead. Every shot is in the light theme unless it
 * asks for dark (the wallet hero is taken in both); the app follows the system theme, so the shot emulates it. Runs
 * only when SHOWCASE_DIR names the output folder (and E2E_WEB_URL the web app), so CI and `npm run test:e2e` skip it:
 *
 *   SHOWCASE_DIR=../../docs/screenshots/web E2E_WEB_URL=http://localhost:13080 npx playwright test e2e/showcase.spec.ts
 */
const outDir = process.env.SHOWCASE_DIR;

const test = base.extend({});
type Theme = "light" | "dark";
const defaultTheme: Theme = "light";
test.use({ viewport: { width: 1440, height: 900 }, colorScheme: defaultTheme });

/**
 * Full-page shots: the viewport grows to the page's height for the shot instead of Playwright stitching the page below
 * it, so the pine rail runs the whole height, the sticky top line stays at the top and the page's soft tint (sized to
 * the viewport) has no seam.
 */
async function fullPageShot(page: Page, file: string): Promise<void> {
  const viewport = page.viewportSize()!;
  const height = await page.evaluate(() => document.documentElement.scrollHeight);
  await page.setViewportSize({ width: viewport.width, height });
  await page.waitForTimeout(500);
  await page.screenshot({ path: file, animations: "disabled" });
  await page.setViewportSize(viewport);
}

interface ShotOptions {
  /** The whole page, not just the viewport. */
  fullPage?: boolean;
  /** The theme for this shot (the app's System setting follows it); light unless given. */
  theme?: Theme;
}

async function shot(target: Page | Locator, name: string, { fullPage = false, theme = defaultTheme }: ShotOptions = {}) {
  const file = path.resolve(outDir!, `${name}.png`);
  const page = "goto" in target ? target : target.page();
  // No focus ring or text selection on the field that was just filled.
  await page.evaluate(() => (document.activeElement as HTMLElement | null)?.blur());
  if (theme !== defaultTheme) {
    await page.emulateMedia({ colorScheme: theme });
    await page.waitForTimeout(500);
  }
  try {
    if (fullPage) await fullPageShot(page, file);
    else await target.screenshot({ path: file, animations: "disabled" });
  } finally {
    if (theme !== defaultTheme) await page.emulateMedia({ colorScheme: defaultTheme });
  }
}

/** The panel around a tab panel or a list: the closest ancestor marked `data-card` (components/ui.tsx). */
const card = (inner: Locator) => inner.locator("xpath=ancestor::*[@data-card][1]");

async function actAs(page: Page, name: string): Promise<void> {
  await page.getByLabel("Acting as").selectOption({ label: name });
}

test("showcase: README screenshots of the web client", async ({ page, baseURL, browser }) => {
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
  if (await pending.waitFor({ timeout: 20_000 }).then(() => true, () => false)) await shot(page, "02-kyc-pending");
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

  // The developer panel after a POST: the top-up's Idempotency-Key and correlation id among the reads that follow it.
  await page.getByRole("button", { name: "Developer", exact: true }).click();
  const devPanel = page.getByRole("complementary", { name: "Developer panel" });
  await devPanel.getByRole("button", { name: "Clear" }).click();
  await topUp(page, 150_000);
  const keyed = devPanel.getByText("Idempotency-Key").first();
  await expect(keyed).toBeVisible();
  await page.waitForTimeout(1_000);
  await keyed.scrollIntoViewIfNeeded();
  await page.mouse.move(0, 0);
  await shot(page, "20-developer-panel");
  await devPanel.getByRole("button", { name: "Close developer panel" }).click();
  await expect(devPanel).toBeHidden();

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
  await expect(page.getByRole("tabpanel").getByText("Transfer rejected")).toBeVisible({ timeout: patience.saga });
  await page.mouse.move(0, 0);
  await shot(card(page.getByRole("tabpanel")), "21-transfer-rejected");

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
  await expect(page.getByRole("tabpanel").getByText("Withdrawal failed")).toBeVisible({ timeout: patience.saga });
  await page.mouse.move(0, 0);
  await shot(card(page.getByRole("tabpanel")), "22-withdrawal-failed");

  const balances = await readBalances(page);
  await expectBalances(page, { held: 0, balance: balances.balance }, { reload: true });
  await chooseTab(page, "Top up");
  await page.mouse.move(0, 0);
  await shot(page, "06-wallet");
  await shot(page, "06-wallet-dark", { theme: "dark" });
  await shot(card(page.getByRole("list", { name: "Transfers" })), "10-history");
  await shot(card(page.getByRole("table", { name: "Ledger entries, newest first" })), "11-ledger");
  await shot(page, "12-wallet-full", { fullPage: true });
  await shot(page, "12-wallet-full-dark", { fullPage: true, theme: "dark" });

  await page.goto("/");
  await expect(page.getByText("Verified").first()).toBeVisible({ timeout: patience.saga });
  await page.waitForTimeout(1_500);
  await shot(page, "05-overview");
  await shot(page.getByRole("region", { name: "Network map" }), "19-network-map");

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
  await expect(page.getByRole("main").getByText("Ivan Sanctioned").first()).toBeVisible({ timeout: patience.saga });
  await page.waitForTimeout(1_500);
  await shot(page, "14-operator");

  // The same app on a phone (390 x 844 at 2x): top bar, bottom tabs and the tall network map.
  const phone = await browser.newContext({
    viewport: { width: 390, height: 844 },
    deviceScaleFactor: 2,
    colorScheme: defaultTheme,
    storageState: await page.context().storageState(),
  });
  const phonePage = await phone.newPage();
  await phonePage.goto(new URL("/", baseURL).toString());
  await expect(phonePage.getByRole("region", { name: "Network map" })).toBeVisible({ timeout: patience.saga });
  await phonePage.waitForTimeout(2_000);
  await shot(phonePage, "23-mobile-web");
  await phone.close();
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
  await shot(page, "18-security", { fullPage: true });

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
