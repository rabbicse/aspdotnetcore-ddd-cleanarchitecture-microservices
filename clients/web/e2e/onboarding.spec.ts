import {
  expect,
  expectEmail,
  expectKycDecision,
  newCustomerPage,
  openWallet,
  patience,
  register,
  test,
  uniqueLastName,
} from "./support";

// Cases 1 and 2 (docs/wallet/README.md): KYC onboarding, decided by Screening.

test("case 1: a cleared customer is verified, gets a wallet and a welcome email", async ({ browser }) => {
  test.setTimeout(patience.onboarding + patience.email + 60_000);
  const { context, page } = await newCustomerPage(browser);
  const lastName = uniqueLastName("Uddin");

  await register(page, "Rahim", lastName);
  await expectKycDecision(page, "Verified");

  // The overview shows the whole journey done, the wallet open.
  await page.goto("/");
  const journey = page.getByRole("list").filter({ hasText: "Register with KYC" });
  await expect(journey.getByRole("link", { name: "Open wallet" })).toBeVisible({ timeout: patience.onboarding });
  await expect(journey.getByText("Step 2, done")).toBeAttached();
  await expect(journey.getByText("Step 3, done")).toBeAttached();
  await expect(journey.getByText("Available ৳0.00")).toBeVisible();

  // The wallet itself: open and empty.
  await openWallet(page);
  await expect(page.getByRole("region", { name: "Balance", exact: true }).getByText("Available balance")).toBeVisible();
  await expect(page.getByText("No entries yet. Top up to get started.")).toBeVisible();

  await expectEmail(page, "Welcome: your wallet is open");
  await context.close();
});

test("case 2: a sanctioned name is rejected and no wallet opens", async ({ browser }) => {
  test.setTimeout(patience.onboarding + patience.email + 60_000);
  const { context, page } = await newCustomerPage(browser);

  // On Screening's fictional demo sanctions list. Every run registers a new customer with it (a new id).
  await register(page, "Ivan", "Sanctioned");
  await expectKycDecision(page, "Rejected");

  // No wallet: the wallet page says so, and keeps saying so (Wallet opens wallets on kyc.customer-verified.v1 only).
  await page.goto("/wallet");
  const noWallet = page.getByRole("alert").filter({ hasText: "No wallet yet" });
  await expect(noWallet).toBeVisible({ timeout: patience.saga });
  await expect(noWallet).toContainText("Current status: Rejected");
  await page.waitForTimeout(5_000);
  await page.reload();
  await expect(page.getByRole("alert").filter({ hasText: "No wallet yet" })).toBeVisible({ timeout: patience.saga });
  await expect(page.getByRole("region", { name: "Balance", exact: true })).toHaveCount(0);

  // The overview marks the screening step failed.
  await page.goto("/");
  await expect(page.getByText("Step 2, failed")).toBeAttached({ timeout: patience.saga });

  await expectEmail(page, "We could not verify your identity");
  await context.close();
});
