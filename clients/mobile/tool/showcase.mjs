/**
 * Not a test: plays the wallet cases with fictional demo customers in the app's web build at phone size (390 x 844 at
 * 2x, Chromium) and saves the README screenshots (docs/screenshots/mobile). It drives the app through Flutter's
 * semantics tree (accessible names), serves the build itself on http://localhost:13080 (the origin the stack's CORS
 * rules allow) and talks to a running stack with the gateway on :18090 and the message sandbox on :18099. With
 * AUTH_MODE=chabi (identity overlay, a build with AUTH_MODE=chabi and CLIENT_ID) it captures sign-in, the authenticator
 * set-up, Security and the two-step sign-in instead. Light theme, except the extra dark wallet shot.
 *
 *   cd clients/mobile && flutter create --platforms web . && flutter build web --no-web-resources-cdn \
 *     --dart-define=GATEWAY_URL=http://localhost:18090 --dart-define=SANDBOX_URL=http://localhost:18099 \
 *     --dart-define=CHABI_URL=http://localhost:18080        # chabi: also AUTH_MODE=chabi and CLIENT_ID=app_…
 *   cd ../web && npm ci && npx playwright install chromium  # Playwright comes from the web client
 *   MOBILE_WEB_DIR=../mobile/build/web SHOWCASE_DIR=../../docs/screenshots/mobile [AUTH_MODE=chabi] \
 *     node ../mobile/tool/showcase.mjs
 *
 * `flutter create --platforms web` adds a web/ folder that is not part of the app: delete it afterwards. Screening
 * decides within a second or two; to catch 02-kyc-pending, pause the screening worker while the shot is taken.
 */
import fs from "node:fs";
import path from "node:path";
import { createHmac, randomUUID } from "node:crypto";
import { createRequire } from "node:module";

const { chromium } = createRequire(new URL("../../web/package.json", import.meta.url))("@playwright/test");

const outDir = process.env.SHOWCASE_DIR;
const webDir = path.resolve(process.env.MOBILE_WEB_DIR ?? "build/web");
const chabi = (process.env.AUTH_MODE ?? "none").toLowerCase() === "chabi";
const origin = "http://localhost:13080";
const gateway = process.env.GATEWAY_URL ?? "http://localhost:18090";
if (!outDir || !fs.existsSync(path.join(webDir, "index.html"))) {
  console.error("Set SHOWCASE_DIR and MOBILE_WEB_DIR (a flutter build web output).");
  process.exit(2);
}
fs.mkdirSync(outDir, { recursive: true });

const types = { ".html": "text/html", ".js": "text/javascript", ".mjs": "text/javascript", ".wasm": "application/wasm",
  ".json": "application/json", ".png": "image/png", ".ttf": "font/ttf", ".otf": "font/otf" };

// The page is served on localhost and calls the stack on other localhost ports: no local-network prompts.
const browser = await chromium.launch({
  args: ["--force-color-profile=srgb", "--hide-scrollbars", "--disable-features=LocalNetworkAccessChecks,BlockInsecurePrivateNetworkRequests"],
});
const context = await browser.newContext({
  viewport: { width: 390, height: 844 },
  deviceScaleFactor: 2,
  hasTouch: true,
  colorScheme: "light",
  serviceWorkers: "block",
});
const page = await context.newPage();
page.on("requestfailed", (request) => console.error("request failed:", request.method(), request.url(), request.failure()?.errorText));
page.on("pageerror", (error) => console.error("page error:", error.message));
await page.route(`${origin}/**`, (route) => {
  let file = decodeURIComponent(new URL(route.request().url()).pathname);
  if (file.endsWith("/")) file += "index.html";
  const full = path.join(webDir, file);
  return fs.existsSync(full) && full.startsWith(webDir)
    ? route.fulfill({ body: fs.readFileSync(full), contentType: types[path.extname(full)] ?? "application/octet-stream" })
    : route.fulfill({ status: 404, body: "" });
});

const button = (name) => page.getByRole("button", { name, exact: typeof name === "string" });
const field = (name) => page.getByRole("textbox", { name });
const wait = (ms) => page.waitForTimeout(ms);
const seen = (locator, timeout = 60_000) => locator.first().waitFor({ state: "attached", timeout });

/** Every semantics node's role, label and text: what the driver can see (printed when a step fails). */
const dump = () =>
  page.evaluate(() =>
    [...document.querySelectorAll("flt-semantics, input, textarea")]
      .map((e) => `${e.getAttribute("role") ?? e.tagName.toLowerCase()}|${e.getAttribute("aria-label") ?? ""}|${e.textContent ?? ""}`)
      .filter((line) => !/^flt-semantics\|\|$/.test(line))
      .join("\n"),
  );

async function tap(locator) {
  const target = locator.first();
  await target.waitFor({ state: "attached", timeout: 60_000 });
  await target.scrollIntoViewIfNeeded().catch(() => {});
  await target.click();
  await wait(400);
}

/** A one-finger swipe from y0 to y1 in the middle of the screen (Flutter scrolls on touch drags, not mouse drags). */
async function swipe(y0, y1) {
  const cdp = await context.newCDPSession(page);
  const point = (y) => [{ x: 195, y }];
  await cdp.send("Input.dispatchTouchEvent", { type: "touchStart", touchPoints: point(y0) });
  for (let step = 1; step <= 12; step++) {
    await cdp.send("Input.dispatchTouchEvent", { type: "touchMove", touchPoints: point(y0 + ((y1 - y0) * step) / 12) });
    await wait(16);
  }
  await cdp.send("Input.dispatchTouchEvent", { type: "touchEnd", touchPoints: [] });
  await cdp.detach();
  await wait(400);
}

async function type(locator, text) {
  await tap(locator);
  await page.keyboard.type(text, { delay: 30 });
  await wait(200);
}

async function shot(name, { theme = "light" } = {}) {
  await page.mouse.move(2, 420); // no hover highlight where the last tap was
  if (theme !== "light") await page.emulateMedia({ colorScheme: theme });
  await wait(theme !== "light" ? 1_200 : 600);
  await page.screenshot({ path: path.join(outDir, `${name}.png`) });
  if (theme !== "light") {
    await page.emulateMedia({ colorScheme: "light" });
    await wait(800);
  }
  console.log("shot", name);
}

/** A finished operation's status screen: wait for Done, let the line settle, take the shot, go back. */
async function finished(name, timeout = 120_000) {
  await seen(button("Done"), timeout);
  await wait(2_500);
  if (name) await shot(name);
  await tap(button("Done"));
  await wait(1_500);
}

/** The gateway rate-limits: on a 429, wait out the window and ask again. */
async function call(method, url, body) {
  for (;;) {
    const response = await fetch(`${gateway}${url}`, {
      method,
      headers: { "content-type": "application/json", ...(method === "POST" ? { "Idempotency-Key": randomUUID() } : {}) },
      body: body ? JSON.stringify(body) : undefined,
    });
    if (response.status === 429) {
      await new Promise((r) => setTimeout(r, 70_000));
      continue;
    }
    return { status: response.status, json: response.status < 300 ? await response.json().catch(() => null) : null };
  }
}

async function until(read, ok, what, timeout = 120_000) {
  const end = Date.now() + timeout;
  for (;;) {
    const value = await read();
    if (ok(value)) return value;
    if (Date.now() > end) throw new Error(`timed out waiting for ${what}`);
    await new Promise((r) => setTimeout(r, 1_500));
  }
}

const walletOf = (customerId) =>
  until(() => call("GET", `/wallet/api/wallets?customerId=${customerId}`), (r) => r.status === 200, "a wallet").then((r) => r.json);

/** A second demo customer, registered and topped up through the APIs, to send and receive money. */
async function counterpart() {
  const { json } = await call("POST", "/kyc/api/customers", { firstName: "Rafiq", lastName: "Islam", dob: "1988-03-14" });
  const wallet = await walletOf(json.id);
  const topUp = await call("POST", `/wallet/api/wallets/${wallet.walletId}/top-ups`, { amount: 1_000_000 });
  if (topUp.status >= 300) throw new Error(`top-up answered ${topUp.status}`);
  await until(() => call("GET", `/wallet/api/wallets/${wallet.walletId}`), (r) => r.json?.availableBalance > 0, "the top-up");
  return { customerId: json.id, walletId: wallet.walletId };
}

const base32 = (secret) => {
  const alphabet = "ABCDEFGHIJKLMNOPQRSTUVWXYZ234567";
  let bits = 0, value = 0;
  const out = [];
  for (const c of secret.replace(/[\s=-]/g, "").toUpperCase()) {
    value = (value << 5) | alphabet.indexOf(c);
    bits += 5;
    if (bits >= 8) {
      bits -= 8;
      out.push((value >> bits) & 255);
    }
  }
  return Buffer.from(out);
};
let lastStep = 0;
/** A TOTP code from a time step not used before (Chabi refuses a code twice). */
async function totp(secret) {
  for (;;) {
    const step = Math.floor(Date.now() / 30_000);
    if (step > lastStep) {
      lastStep = step;
      const counter = Buffer.alloc(8);
      counter.writeBigUInt64BE(BigInt(step));
      const digest = createHmac("sha1", base32(secret)).update(counter).digest();
      const offset = digest.at(-1) & 15;
      return String((digest.readUInt32BE(offset) & 0x7fffffff) % 1_000_000).padStart(6, "0");
    }
    await new Promise((r) => setTimeout(r, 500));
  }
}

async function registerCustomer(first, last, name) {
  await type(field("First name"), first);
  await type(field("Last name"), last);
  await tap(button(/Date of birth/));
  await wait(800);
  await tap(button(/^12, /));
  await tap(button("OK"));
  await wait(600);
  if (name) await shot(name);
  await tap(button("Register"));
}

async function noAuth() {
  let customerId;
  page.on("response", async (response) => {
    if (response.request().method() === "POST" && response.url().endsWith("/kyc/api/customers") && response.ok())
      customerId = (await response.json()).id;
  });

  // Case 1: onboarding.
  await seen(field("First name"));
  await registerCustomer("Nadia", "Karim", "01-register");
  if (await seen(page.getByText(/Checking your details/), 20_000).then(() => true, () => false)) {
    await wait(800);
    await shot("02-kyc-pending");
  }
  await seen(button("Top up"), 180_000);
  await wait(2_000);

  // Someone sends Nadia money (through the APIs), so her history has a received transfer.
  const other = await counterpart();
  const mine = await walletOf(customerId);
  const received = await call("POST", "/wallet/api/transfers", { fromWalletId: other.walletId, toWalletId: mine.walletId, amount: 400_000 });
  await until(() => call("GET", `/wallet/api/transfers/${received.json.transferId ?? received.json.id}`), (r) => r.json?.status === "Completed", "the received transfer");

  // Case 3: top-up.
  await tap(button("Top up"));
  await type(field(/Amount/), "80000");
  await shot("04-top-up");
  await tap(button("Top up").last());
  await seen(page.getByText(/Balance ৳84,000/), 90_000);
  await wait(1_500);

  // Case 4: send money, with the confirmation step.
  await tap(button("Send"));
  await tap(field(/customer id/));
  await page.keyboard.insertText(other.customerId);
  await type(field(/Amount/), "2500");
  await tap(button("Send").last());
  await seen(button("Cancel"));
  await shot("05-send-confirm");
  await tap(button("Send").last());
  await finished("06-transfer-status");

  // Case 6: a withdrawal the bank pays, then one it declines (watched in the developer sheet on the way).
  await tap(button("Withdraw"));
  await type(field("Bank account reference"), "OK-DBBL-0042");
  await type(field(/Amount/), "12000");
  await tap(button("Withdraw").last());
  await seen(button("Cancel"));
  await tap(button("Withdraw").last());
  await finished("09-withdrawal-status", 240_000);

  // An empty journal first, so the sheet holds only this withdrawal's calls and pushes.
  await tap(button("Developer"));
  await tap(button("Clear"));
  await page.mouse.click(195, 100); // above the sheet: dismiss it
  await wait(800);
  await tap(button("Withdraw"));
  await type(field("Bank account reference"), "FAIL-BRAC-0007");
  await type(field(/Amount/), "3000");
  await tap(button("Withdraw").last());
  await seen(button("Cancel"));
  await tap(button("Withdraw").last());
  await wait(4_000);
  await tap(button("Developer"));
  // Swipe the sheet up to its full height, then the journal to its end, where the POST is (newest first).
  await swipe(247, 30);
  for (let i = 0; i < 6; i++) await swipe(760, 260);
  await wait(1_500);
  const post = page.getByText(/POST \/wallet\/api\/withdrawals,/);
  await seen(post);
  await wait(1_000);
  await shot("15-developer-sheet");
  await page.mouse.click(195, 20); // above the full-height sheet: dismiss it
  await wait(800);
  await wait(800);
  await finished("16-withdrawal-failed", 300_000);

  // The wallet with the declined withdrawal on the live line, in both themes; then the histories and the inbox.
  await shot("03-wallet");
  await shot("03-wallet-dark", { theme: "dark" });
  await tap(button("Transfers"));
  await page.mouse.wheel(0, 380);
  await wait(1_500);
  await shot("07-transfers");
  await tap(button("Withdrawals"));
  await wait(1_500);
  await shot("08-withdrawals");
  await tap(page.getByRole("tab", { name: /Inbox/ }).or(button(/Inbox/)));
  await seen(page.getByText(/sent|withdraw/i), 90_000);
  await wait(3_000);
  await shot("10-inbox");
}

let enrolmentSecret;
/** Chabi's answer to the authenticator enrolment carries the setup key (a base32 secret). */
function watchEnrolment() {
  page.on("response", async (response) => {
    if (!/mfa|totp/i.test(response.url()) || !response.ok()) return;
    const body = await response.text().catch(() => "");
    const match = /"(?:secret|key|setup_key|manual_entry_key)"\s*:\s*"([A-Z2-7 =]{16,})"/i.exec(body);
    if (match) enrolmentSecret = match[1];
  });
}

async function signedIn() {
  watchEnrolment();
  const account = { name: "Rumana Ahmed", email: "rumana@wallet.example", password: "Showcase-Passw0rd-2026" };
  await seen(field("Email"));
  await type(field("Email"), account.email);
  await shot("11-sign-in");

  await tap(button("Create account"));
  await type(field(/Name/), account.name);
  await type(field("Password"), account.password);
  await tap(button("Create account").last());
  await seen(field("First name"), 60_000);
  await registerCustomer("Rumana", "Ahmed");
  await seen(button("Top up"), 180_000);
  await wait(1_500);

  // Two-step verification: password, QR code and key, the code, recovery codes.
  await tap(button("Account"));
  await tap(page.getByRole("menuitem", { name: /Security/ }).or(page.getByText("Security", { exact: true })));
  await tap(button("Turn on"));
  await type(field("Password"), account.password);
  await tap(button(/Continue|Turn on|Set up/).last());
  await seen(page.getByText("QR code for your authenticator app"));
  await wait(1_000);
  // The setup key is not in the semantics tree: take it from Chabi's enrolment answer (see enrolmentSecret).
  const secret = enrolmentSecret;
  if (!secret) throw new Error("no setup key on the screen");
  await wait(1_000);
  await shot("13-totp-setup");
  await type(field("Code"), await totp(secret));
  await tap(button("Turn on").last());
  await tap(button("I saved them"));
  await seen(page.getByText("On: authenticator app"));
  await wait(1_500);
  await shot("14-security");

  // Sign in again: password, then the code from the app.
  await tap(button("Sign out"));
  await seen(field("Email"));
  await type(field("Email"), account.email);
  await type(field("Password"), account.password);
  await tap(button("Sign in").last());
  await seen(page.getByText("Two-step verification"));
  await type(field("Code"), await totp(secret));
  await shot("12-mfa-step");
  await tap(button("Verify"));
  await seen(button("Account"));
}

try {
  await page.goto(`${origin}/`);
  await wait(5_000);
  await page.evaluate(() => document.querySelector("flt-semantics-placeholder")?.click());
  await wait(1_000);
  await (chabi ? signedIn() : noAuth());
} catch (error) {
  console.error("FAILED:", error.message);
  await page.screenshot({ path: path.join(outDir, "failure.png") }).catch(() => {});
  console.error(await dump().catch(() => ""));
  process.exitCode = 1;
} finally {
  await browser.close();
}
