import type { ConsoleMessage, WebSocket } from "@playwright/test";
import {
  balanceRegion,
  expect,
  expectKycDecision,
  newCustomerPage,
  patience,
  register,
  test,
  uniqueLastName,
} from "./support";

// Every page loads for a new visitor without a console error, and the wallet screen's live-updates WebSocket
// (Realtime, through the gateway) connects.

const pages = [
  { path: "/", heading: "Your wallet, end to end", link: "Overview" },
  { path: "/onboarding", heading: "Onboarding", link: "Onboarding" },
  { path: "/wallet", heading: "Wallet", link: "Wallet" },
  { path: "/notifications", heading: "Notifications", link: "Notifications" },
  { path: "/operator", heading: "Operator", link: "Operator" },
];

test("every page loads without console errors", async ({ page }) => {
  const errors: string[] = [];
  page.on("console", (message: ConsoleMessage) => {
    if (message.type() === "error") errors.push(`${page.url()}: ${message.text()}`);
  });
  page.on("pageerror", (error) => errors.push(`${page.url()}: ${error.message}`));

  for (const { path, heading, link } of pages) {
    const response = await page.goto(path);
    expect(response?.status(), path).toBe(200);
    await expect(page.getByRole("heading", { name: heading, level: 1 })).toBeVisible();
    await expect(page.getByRole("navigation", { name: "Main" }).getByRole("link", { name: link, exact: true })).toHaveAttribute(
      "aria-current",
      "page",
    );
    await page.waitForLoadState("networkidle");
  }

  // The operator page lists KYC's customers through the gateway.
  await page.goto("/operator");
  await expect(page.getByRole("heading", { name: /\d+ customers/ })).toBeVisible({ timeout: patience.saga });

  // A fresh visitor has no customer yet: the wallet points to onboarding.
  await page.goto("/wallet");
  await expect(page.getByRole("link", { name: "Register for KYC" })).toBeVisible();

  // The header's navigation works client-side.
  await page.getByRole("navigation", { name: "Main" }).getByRole("link", { name: "Notifications" }).click();
  await expect(page).toHaveURL(/\/notifications$/);
  await expect(page.getByRole("heading", { name: "Notifications", level: 1 })).toBeVisible();

  expect(errors).toEqual([]);
});

test("the wallet screen connects to Realtime over a WebSocket", async ({ browser }) => {
  test.setTimeout(patience.onboarding + patience.saga + 60_000);
  const { context, page } = await newCustomerPage(browser);
  await register(page, "Rahim", uniqueLastName("Uddin"));
  await expectKycDecision(page, "Verified");

  // The socket opens once the wallet screen has a wallet; Realtime greets every connection with a "hello".
  let greeted: WebSocket | null = null;
  page.on("websocket", (socket) => {
    if (!socket.url().includes("walletId=")) return;
    socket.on("framereceived", ({ payload }) => {
      if (typeof payload === "string" && /"type"\s*:\s*"hello"/.test(payload)) greeted = socket;
    });
  });
  await page.goto("/wallet");
  await expect(balanceRegion(page)).toBeVisible({ timeout: patience.onboarding });

  await expect.poll(() => greeted !== null, { message: "a hello from Realtime", timeout: patience.saga }).toBe(true);
  const socket = greeted as WebSocket | null;
  expect(socket?.url()).toMatch(/^wss?:\/\/.+\?walletId=/);
  expect(socket?.isClosed()).toBe(false);
  await context.close();
});
