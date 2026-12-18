import { expect, expectBalances, onboardVerified, patience, readBalances, chooseTab, taka, test } from "./support";

// Case 3: a top-up is accepted (202, Pending), the card gateway (Partners) answers through Kafka, Wallet credits it
// once. The UI polls the top-up until it is Completed.

test("case 3: a top-up is credited once, even when the first answer is lost and the form is submitted again", async ({
  browser,
}) => {
  test.setTimeout(patience.onboarding + 2 * patience.saga + 60_000);
  const alice = await onboardVerified(browser, "Rahim", "Uddin");
  const { page } = alice;
  const before = await readBalances(page);
  const amount = 123_456; // ৳1,234.56

  // The first answer is lost on the way back: the request reaches Wallet (route.fetch), the browser gets a network
  // error. The outcome is unknown, so the form keeps its Idempotency-Key, and submitting again re-sends it.
  let lost = 0;
  await page.route("**/backend/wallet/api/wallets/*/top-ups", async (route) => {
    if (lost++ > 0) return route.continue();
    await route.fetch();
    await route.abort("failed");
  });

  await chooseTab(page, "Top up");
  const panel = page.getByRole("tabpanel");
  await panel.getByLabel("Amount (৳)").fill(taka(amount));
  await panel.getByRole("button", { name: "Top up" }).click();
  await expect(panel.getByRole("status").filter({ hasText: "The outcome is unknown" })).toBeVisible();

  await panel.getByRole("button", { name: "Top up" }).click();
  // Wallet replays its first answer (Idempotency-Replayed: true); the UI then follows that top-up to the end.
  await expect(panel.getByRole("status").filter({ hasText: "Already applied" })).toBeVisible({ timeout: patience.saga });
  expect(lost).toBe(2);

  // Credited once.
  await expectBalances(page, { balance: before.balance + amount, available: before.available + amount, held: 0 });
  const ledger = page.getByRole("table", { name: "Ledger entries, newest first" });
  await expect(ledger.getByRole("row").filter({ hasText: "Top up" })).toHaveCount(1, { timeout: patience.saga });
  await expect(ledger.getByRole("row").filter({ hasText: `+৳${taka(amount)}` })).toHaveCount(1);

  // And it stays that way: a reload reads the server's state again.
  await page.waitForTimeout(3_000);
  await expectBalances(page, { balance: before.balance + amount }, { reload: true });
  await expect(ledger.getByRole("row").filter({ hasText: "Top up" })).toHaveCount(1);

  // A new top-up (a new attempt, a new key) is credited as well.
  await page.unroute("**/backend/wallet/api/wallets/*/top-ups");
  await chooseTab(page, "Top up");
  await panel.getByLabel("Amount (৳)").fill(taka(10_000));
  await panel.getByRole("button", { name: "Top up" }).click();
  await expect(panel.getByRole("status").filter({ hasText: "Topped up" })).toBeVisible({ timeout: patience.saga });
  await expect(panel.getByText("৳100.00 added.")).toBeVisible();
  await expectBalances(page, { balance: before.balance + amount + 10_000 });
  await expect(ledger.getByRole("row").filter({ hasText: "Top up" })).toHaveCount(2, { timeout: patience.saga });

  await alice.context.close();
});
