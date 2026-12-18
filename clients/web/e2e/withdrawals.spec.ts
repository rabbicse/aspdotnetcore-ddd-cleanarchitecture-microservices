import type { Page } from "@playwright/test";
import {
  chooseTab,
  expect,
  expectBalances,
  expectEmail,
  onboardVerified,
  operationRow,
  patience,
  readBalances,
  taka,
  test,
  topUp,
  uniqueSuffix,
} from "./support";

// Case 6: the amount is held while Payout pays it through the fake bank. An OK- beneficiary is paid (the hold is
// captured), a FAIL- one is always declined (the hold is released: compensation).

async function withdraw(page: Page, bankAccountRef: string, minor: number): Promise<void> {
  await chooseTab(page, "Withdraw");
  const panel = page.getByRole("tabpanel");
  await panel.getByLabel("Bank account reference").fill(bankAccountRef);
  await panel.getByLabel("Amount (৳)").fill(taka(minor));
  await panel.getByRole("button", { name: "Withdraw" }).click();
  await expect(panel.getByRole("status").filter({ hasText: "Withdrawal started" })).toBeVisible({ timeout: patience.saga });
}

test("case 6: an OK- withdrawal is paid out, a FAIL- one is compensated", async ({ browser }) => {
  test.setTimeout(patience.onboarding + patience.saga + patience.payout + 2 * patience.email + 60_000);
  const alice = await onboardVerified(browser, "Rahim", "Uddin");
  const { page } = alice;
  const run = uniqueSuffix().toUpperCase();
  const paid = 100_000; // ৳1,000.00
  const declined = 150_000; // ৳1,500.00: another amount, so the two rows tell apart

  await topUp(page, 500_000);
  const before = await readBalances(page);

  await withdraw(page, `OK-${run}`, paid);
  await withdraw(page, `FAIL-${run}`, declined);

  const paidRow = operationRow(page, "Withdrawal", paid);
  const declinedRow = operationRow(page, "Withdrawal", declined);
  await expect(paidRow).toBeVisible();
  await expect(declinedRow).toBeVisible();

  await expect(declinedRow.getByText("Failed", { exact: true })).toBeVisible({ timeout: patience.payout });
  await expect(paidRow.getByText("Completed", { exact: true })).toBeVisible({ timeout: patience.payout });

  // One paid out, one released: nothing left on hold, and only the paid one is in the ledger.
  await expectBalances(page, { balance: before.balance - paid, available: before.balance - paid, held: 0 });
  const withdrawals = page.getByRole("table", { name: "Ledger entries, newest first" }).getByRole("row").filter({ hasText: "Withdrawal" });
  await expect(withdrawals).toHaveCount(1, { timeout: patience.saga });
  await expect(withdrawals).toContainText(`-৳${taka(paid)}`);

  await expectEmail(page, /^Your withdrawal of .+ was paid out$/);
  await expectEmail(page, /^Your withdrawal of .+ failed$/);
  await alice.context.close();
});
