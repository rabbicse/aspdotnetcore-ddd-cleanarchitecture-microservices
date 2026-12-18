import { test as base, expect, type APIRequestContext, type BrowserContext, type CDPSession, type Page } from "@playwright/test";
import { authMode, uniqueSuffix } from "./support";
import { TotpDevice } from "./totp";

/**
 * Chabi sign-in through the web client (AUTH_MODE=chabi): sign-up, route protection, two-step sign-in with an
 * authenticator app (codes computed here, RFC 6238) and recovery codes, password reset and email verification through
 * the emails in the message sandbox, and passkeys and security keys on Chromium's virtual authenticator (CDP).
 *
 * Needs a stack with the identity, notification, web and gateway overlays, the web app in Chabi mode, and wallet-app's
 * webauthn_origins listing the web app's origin (identity-init). Skipped unless E2E_WEB_URL is set and
 * E2E_AUTH_MODE=chabi; the other specs skip in that mode (they play demo customers).
 */

const test = base.extend<{ requireChabi: void }>({
  requireChabi: [
    async ({ baseURL }, use, testInfo) => {
      testInfo.skip(!baseURL, "E2E_WEB_URL is not set: no stack to test against");
      testInfo.skip(authMode !== "chabi", "E2E_AUTH_MODE is not chabi: the web app runs without sign-in");
      await use();
    },
    { auto: true },
  ],
});

const emailWait = 60_000;

interface Account {
  name: string;
  email: string;
  password: string;
}

function newAccount(label: string): Account {
  const suffix = uniqueSuffix();
  return { name: `E2E ${label}`, email: `e2e-${label}-${suffix}@wallet.example`, password: `pw-${suffix}-${uniqueSuffix()}-Aa1` };
}

const header = (page: Page) => page.getByRole("banner");
const region = (page: Page, name: string) => page.getByRole("region", { name, exact: true });

async function signUp(page: Page, account: Account): Promise<void> {
  await page.goto("/sign-in");
  await page.getByRole("button", { name: "Create an account" }).click();
  await page.getByLabel("Name").fill(account.name);
  await page.getByLabel("Email").fill(account.email);
  await page.getByLabel("Password").fill(account.password);
  await page.getByRole("button", { name: "Create account" }).click();
  await expect(header(page).getByRole("button", { name: "Sign out" })).toBeVisible();
}

async function submitPassword(page: Page, account: Pick<Account, "email" | "password">): Promise<void> {
  await page.getByLabel("Email").fill(account.email);
  await page.getByLabel("Password").fill(account.password);
  await page.getByRole("button", { name: "Sign in", exact: true }).click();
}

async function signOut(page: Page): Promise<void> {
  await header(page).getByRole("button", { name: "Sign out" }).click();
  await expect(page).toHaveURL(/\/sign-in/);
  await expect(page.getByRole("heading", { name: "Sign in", level: 1 })).toBeVisible();
}

async function expectSignedIn(page: Page): Promise<void> {
  await expect(header(page).getByRole("button", { name: "Sign out" })).toBeVisible();
}

/** Turns on two-step sign-in on /security and returns the authenticator and the recovery codes. */
async function enrolTotp(page: Page, account: Account): Promise<{ device: TotpDevice; recoveryCodes: string[] }> {
  await page.goto("/security");
  const section = region(page, "Two-step sign-in");
  await section.getByLabel("Your password").fill(account.password);
  await section.getByRole("button", { name: "Set up authenticator app" }).click();
  await expect(section.getByRole("img", { name: "QR code for your authenticator app" })).toBeVisible();
  const secret = (await section.getByLabel("Setup key").innerText()).trim();
  expect(secret).toMatch(/^[A-Z2-7]+=*$/);
  const device = new TotpDevice(secret);

  await section.getByLabel("Code from the app").fill(await device.nextCode());
  await section.getByRole("button", { name: "Turn on" }).click();
  const list = section.getByRole("list", { name: "Recovery codes" });
  await expect(list).toBeVisible();
  const recoveryCodes = (await list.getByRole("listitem").allInnerTexts()).map((code) => code.trim());
  expect(recoveryCodes).toHaveLength(10);
  await section.getByRole("button", { name: "I have saved them" }).click();
  await expect(section.getByText("On", { exact: true })).toBeVisible();
  await expect(section.getByText("10 recovery codes left")).toBeVisible();
  return { device, recoveryCodes };
}

interface SandboxMessage {
  subject: string;
  text: string;
  receivedOn: string;
}

/** The newest email to `to` whose subject matches, read through the web app's /backend/sandbox proxy. */
async function waitForEmail(request: APIRequestContext, to: string, subject: RegExp, after = 0): Promise<SandboxMessage> {
  let found: SandboxMessage | undefined;
  await expect(async () => {
    const response = await request.get(`/backend/sandbox/api/messages?to=${encodeURIComponent(to)}`);
    expect(response.ok()).toBe(true);
    const { items } = (await response.json()) as { items: SandboxMessage[] };
    found = items.find((item) => subject.test(item.subject) && Date.parse(item.receivedOn) >= after);
    expect(found, `an email "${subject}" to ${to}`).toBeDefined();
  }).toPass({ timeout: emailWait, intervals: [1_000, 2_000, 3_000] });
  return found!;
}

/** The token of the link in one of Chabi's emails (…/reset-password?token=chp_…, …/verify-email?token=chv_…). */
function linkToken(message: SandboxMessage, path: string): string {
  const match = new RegExp(`${path}\\?token=([A-Za-z0-9_-]+)`).exec(message.text);
  expect(match, `a ${path} link in: ${message.text}`).not.toBeNull();
  return match![1];
}

/** Chromium's virtual authenticator: a platform authenticator with user verification, like a laptop's fingerprint reader. */
async function addVirtualAuthenticator(context: BrowserContext, page: Page): Promise<CDPSession> {
  const cdp = await context.newCDPSession(page);
  await cdp.send("WebAuthn.enable");
  await cdp.send("WebAuthn.addVirtualAuthenticator", {
    options: {
      protocol: "ctap2",
      transport: "internal",
      hasResidentKey: true,
      hasUserVerification: true,
      isUserVerified: true,
      automaticPresenceSimulation: true,
    },
  });
  return cdp;
}

test("pages need a session: a visitor goes to sign-in and comes back afterwards", async ({ page }) => {
  const account = newAccount("guard");
  await page.goto("/wallet");
  await expect(page).toHaveURL(/\/sign-in\?returnTo=%2Fwallet$/);

  // A returnTo to another site is ignored.
  await page.goto("/sign-in?returnTo=https%3A%2F%2Fevil.example%2F");
  await page.getByRole("button", { name: "Create an account" }).click();
  await page.getByLabel("Name").fill(account.name);
  await page.getByLabel("Email").fill(account.email);
  await page.getByLabel("Password").fill(account.password);
  await page.getByRole("button", { name: "Create account" }).click();
  await expect(page).toHaveURL(/\/$/);
  await expectSignedIn(page);

  // Signed in, back to the page asked for; no operator link or page for a customer.
  await signOut(page);
  await page.goto("/notifications");
  await expect(page).toHaveURL(/\/sign-in\?returnTo=%2Fnotifications$/);
  await submitPassword(page, account);
  await expect(page).toHaveURL(/\/notifications$/);
  await expect(page.getByRole("navigation", { name: "Main" }).getByRole("link", { name: "Operator" })).toHaveCount(0);
  await page.goto("/operator");
  await expect(page).toHaveURL(/\/$/);

  // Signing out forgets what this browser kept for the user.
  await page.evaluate(() => {
    localStorage.setItem("wallet-web:customer:someone", '"c1"');
    localStorage.setItem("wallet-web:operations:w1", "[]");
  });
  await signOut(page);
  const left = await page.evaluate(() => Object.keys(localStorage).filter((key) => /^wallet-web:(customer|operations):/.test(key)));
  expect(left).toEqual([]);
});

test("two-step sign-in with an authenticator app and a recovery code", async ({ page }) => {
  test.setTimeout(180_000);
  const account = newAccount("totp");
  await signUp(page, account);
  const { device, recoveryCodes } = await enrolTotp(page, account);

  // Password, then a code.
  await signOut(page);
  await submitPassword(page, account);
  await expect(page.getByRole("heading", { name: "Two-step sign-in", level: 1 })).toBeVisible();
  await page.getByLabel("Authentication code").fill("000000");
  await page.getByRole("button", { name: "Verify" }).click();
  await expect(page.getByRole("alert").filter({ hasText: "wrong" })).toBeVisible();
  await page.getByLabel("Authentication code").fill(await device.nextCode());
  await page.getByRole("button", { name: "Verify" }).click();
  await expectSignedIn(page);

  // Or a recovery code, once.
  await signOut(page);
  await submitPassword(page, account);
  await page.getByLabel("Authentication code").fill(recoveryCodes[0]);
  await page.getByRole("button", { name: "Verify" }).click();
  await expectSignedIn(page);
  await page.goto("/security");
  await expect(region(page, "Two-step sign-in").getByText("9 recovery codes left")).toBeVisible();

  // The sessions list marks this browser.
  await expect(region(page, "Signed-in devices").getByText("This browser")).toBeVisible();

  // Chabi emailed the change (to the message sandbox).
  await waitForEmail(page.request, account.email, /Two-step sign-in was/);
});

test("forgot password and email verification through the emails in the message sandbox", async ({ page }) => {
  test.setTimeout(180_000);
  const account = newAccount("reset");
  const started = Date.now() - 5_000;
  await signUp(page, account);

  // Registration sent a verification link to the web app's /verify-email page.
  const verification = await waitForEmail(page.request, account.email, /Verify your email address/, started);
  await page.goto(`/verify-email?token=${linkToken(verification, "/verify-email")}`);
  await page.getByRole("button", { name: "Confirm my email address" }).click();
  await expect(page.getByText("Email verified")).toBeVisible();
  await page.goto("/security");
  await expect(region(page, "Account").getByText("Verified", { exact: true })).toBeVisible();

  // Forgot the password.
  await signOut(page);
  await page.getByRole("link", { name: "Forgot your password?" }).click();
  await page.getByLabel("Email").fill(account.email);
  await page.getByRole("button", { name: "Send reset link" }).click();
  await expect(page.getByText("Check your email")).toBeVisible();

  const reset = await waitForEmail(page.request, account.email, /Reset your password/, started);
  const newPassword = `${account.password}-new`;
  await page.goto(`/reset-password?token=${linkToken(reset, "/reset-password")}`);
  await page.getByLabel("New password", { exact: true }).fill(newPassword);
  await page.getByLabel("Repeat the new password").fill(newPassword);
  await page.getByRole("button", { name: "Set new password" }).click();
  await expect(page.getByText("Password changed")).toBeVisible();

  // The old password no longer works; the new one does.
  await page.goto("/sign-in");
  await submitPassword(page, account);
  await expect(page.getByRole("alert").filter({ hasText: "The email or password is wrong." })).toBeVisible();
  await submitPassword(page, { email: account.email, password: newPassword });
  await expectSignedIn(page);

  // A reset link works once.
  await page.goto(`/reset-password?token=${linkToken(reset, "/reset-password")}`);
  await page.getByLabel("New password", { exact: true }).fill(`${newPassword}-again`);
  await page.getByLabel("Repeat the new password").fill(`${newPassword}-again`);
  await page.getByRole("button", { name: "Set new password" }).click();
  await expect(page.getByRole("alert").filter({ hasText: "invalid, used or expired" })).toBeVisible();
});

test("passkeys and security keys on a virtual authenticator", async ({ browser }) => {
  test.setTimeout(180_000);
  const context = await browser.newContext();
  const page = await context.newPage();
  await addVirtualAuthenticator(context, page);
  const account = newAccount("passkey");
  await signUp(page, account);

  // A passkey: the password only (no MFA yet).
  await page.goto("/security");
  const passkeys = region(page, "Passkeys");
  await passkeys.getByLabel("Passkey name").fill("Laptop");
  await passkeys.getByLabel("Your password").fill(account.password);
  await passkeys.getByRole("button", { name: "Add passkey" }).click();
  await expect(passkeys.getByRole("list", { name: "Your passkeys" }).getByText("Laptop", { exact: true })).toBeVisible();

  // Sign in with it, no password.
  await signOut(page);
  await page.getByRole("button", { name: "Sign in with a passkey" }).click();
  await expectSignedIn(page);

  // A passkey stands in for both steps once two-step sign-in is on: no code asked.
  const { device } = await enrolTotp(page, account);
  await signOut(page);
  await page.getByRole("button", { name: "Sign in with a passkey" }).click();
  await expectSignedIn(page);

  // A security key as the second step (the sign-in's allowCredentials name it, so the authenticator offers it, not
  // the passkey it also holds).
  await page.goto("/security");
  const keys = region(page, "Security keys");
  await keys.getByLabel("Key name").fill("Office key");
  await keys.getByLabel("Your password").fill(account.password);
  await keys.getByLabel("Code").fill(await device.nextCode());
  await keys.getByRole("button", { name: "Add security key" }).click();
  await expect(keys.getByRole("list", { name: "Your security keys" }).getByText("Office key", { exact: true })).toBeVisible();

  await signOut(page);
  await submitPassword(page, account);
  await expect(page.getByRole("heading", { name: "Two-step sign-in", level: 1 })).toBeVisible();
  await page.getByRole("button", { name: "Use a security key" }).click();
  await expectSignedIn(page);

  // Remove the passkey (password needed).
  await page.goto("/security");
  await region(page, "Passkeys").getByRole("button", { name: "Remove Laptop" }).click();
  await region(page, "Passkeys").getByLabel("Your password").first().fill(account.password);
  await region(page, "Passkeys").getByRole("button", { name: "Confirm removal" }).click();
  await expect(region(page, "Passkeys").getByText("None yet.")).toBeVisible();
  await context.close();
});

test("changing the password keeps this session", async ({ page }) => {
  const account = newAccount("change");
  await signUp(page, account);
  await page.goto("/security");
  const section = region(page, "Password");
  await section.getByLabel("Current password").fill(account.password);
  await section.getByLabel("New password").fill(`${account.password}-2`);
  await section.getByRole("button", { name: "Change password" }).click();
  await expect(section.getByText("Password changed.")).toBeVisible();
  await page.reload();
  await expectSignedIn(page);

  await signOut(page);
  await submitPassword(page, { email: account.email, password: `${account.password}-2` });
  await expectSignedIn(page);
});
