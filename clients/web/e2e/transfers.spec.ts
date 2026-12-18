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
} from "./support";

// Cases 4 and 5: a transfer between two customers, each in a browser context of their own. The sender's funds are
// held while Screening checks the transfer; cleared, both wallets are posted; flagged, the hold is released.

const transferLimit = 5_000_000; // Screening flags transfers over ৳50,000.00

/** Sends money from the page's wallet to another customer, typed in by id (this browser does not know them). */
async function send(page: Page, recipientId: string, minor: number): Promise<void> {
  await chooseTab(page, "Send");
  const panel = page.getByRole("tabpanel");
  await panel.getByLabel("Recipient customer id").fill(recipientId);
  await panel.getByLabel("Amount (৳)").fill(taka(minor));
  await panel.getByRole("button", { name: "Send" }).click();
  await expect(panel.getByRole("status").filter({ hasText: "Transfer started" })).toBeVisible({ timeout: patience.saga });
}

test("case 4: a transfer cleared by screening moves the money between two customers", async ({ browser }) => {
  test.setTimeout(2 * patience.onboarding + 2 * patience.saga + patience.email + 60_000);
  const [alice, bob] = await Promise.all([onboardVerified(browser, "Rahim", "Uddin"), onboardVerified(browser, "Karim", "Ahmed")]);

  await topUp(alice.page, 1_000_000); // ৳10,000.00
  const aliceBefore = await readBalances(alice.page);
  const bobBefore = await readBalances(bob.page);
  const amount = 250_000; // ৳2,500.00

  await send(alice.page, bob.id, amount);
  const row = operationRow(alice.page, "Transfer", amount);
  await expect(row).toBeVisible();
  await expect(row.getByText("Completed", { exact: true })).toBeVisible({ timeout: patience.saga });

  await expectBalances(alice.page, {
    balance: aliceBefore.balance - amount,
    available: aliceBefore.balance - amount,
    held: 0,
  });
  await expect(
    alice.page.getByRole("table", { name: "Ledger entries, newest first" }).getByRole("row").filter({ hasText: "Transfer" }),
  ).toContainText(`-৳${taka(amount)}`, { timeout: patience.saga });

  // Bob's page did not start the transfer: it learns of it by a push, a poll or a reload.
  await expectBalances(bob.page, { balance: bobBefore.balance + amount, available: bobBefore.available + amount }, { reload: true });
  await expect(
    bob.page.getByRole("table", { name: "Ledger entries, newest first" }).getByRole("row").filter({ hasText: "Transfer" }),
  ).toContainText(`+৳${taka(amount)}`);

  await expectEmail(alice.page, /^You sent/);
  await expectEmail(bob.page, /^You received/);
  await Promise.all([alice.context.close(), bob.context.close()]);
});

test("case 5: a transfer over the limit is rejected and the hold released", async ({ browser }) => {
  test.setTimeout(2 * patience.onboarding + 2 * patience.saga + 60_000);
  const [alice, bob] = await Promise.all([onboardVerified(browser, "Rahim", "Uddin"), onboardVerified(browser, "Karim", "Ahmed")]);
  const amount = transferLimit + 1; // ৳50,000.01

  await topUp(alice.page, amount);
  const aliceBefore = await readBalances(alice.page);
  const bobBefore = await readBalances(bob.page);

  await send(alice.page, bob.id, amount);
  const row = operationRow(alice.page, "Transfer", amount);
  await expect(row.getByText("Rejected", { exact: true })).toBeVisible({ timeout: patience.saga });
  await expect(row).toContainText("amount-over-limit");

  // Compensation: the hold is released, nothing left the wallet, Bob got nothing.
  await expectBalances(alice.page, { balance: aliceBefore.balance, available: aliceBefore.available, held: 0 });
  await expect(
    alice.page.getByRole("table", { name: "Ledger entries, newest first" }).getByRole("row").filter({ hasText: "Transfer" }),
  ).toHaveCount(0);
  await expectBalances(bob.page, { balance: bobBefore.balance }, { reload: true });

  await expectEmail(alice.page, /was not sent$/);
  await Promise.all([alice.context.close(), bob.context.close()]);
});
