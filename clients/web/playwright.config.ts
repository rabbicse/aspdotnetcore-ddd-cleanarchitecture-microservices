import { defineConfig, devices } from "@playwright/test";

/**
 * Browser end-to-end tests (e2e/): the six core wallet cases driven through this web client on the running compose
 * stack (web on :13080, every API behind the gateway). E2E_WEB_URL names the web app; unset, every spec skips, like
 * the repository's other end-to-end suites. See README.md, "Browser end-to-end tests (Playwright)".
 */
const baseURL = process.env.E2E_WEB_URL;
const ci = !!process.env.CI;

export default defineConfig({
  testDir: "./e2e",
  // Screening, the sagas and the notifications take seconds; a payout with retries up to a few minutes. Each spec
  // sets its own budget where it waits longer than this.
  timeout: 180_000,
  expect: { timeout: 15_000 },
  fullyParallel: true,
  forbidOnly: ci,
  retries: ci ? 1 : 0,
  // The stack is shared (and small on CI): a couple of customers at a time is plenty.
  workers: 2,
  reporter: ci ? [["list"], ["html", { open: "never" }], ["github"]] : [["list"], ["html", { open: "never" }]],
  use: {
    baseURL,
    trace: "retain-on-failure",
    screenshot: "only-on-failure",
    video: "retain-on-failure",
    actionTimeout: 15_000,
    navigationTimeout: 30_000,
  },
  projects: [{ name: "chromium", use: { ...devices["Desktop Chrome"] } }],
});
