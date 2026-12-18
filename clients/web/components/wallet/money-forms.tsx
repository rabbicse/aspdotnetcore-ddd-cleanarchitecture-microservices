"use client";

import { useState, type FormEvent, type ReactNode } from "react";
import { api } from "@/lib/api";
import { ApiError } from "@/lib/api/http";
import { waitForTopUp, type TopUp, type Wallet } from "@/lib/api/wallet";
import { useIdentity } from "@/lib/client/identity";
import { sendIdempotent, type IdempotencyKeys } from "@/lib/idempotency";
import { formatMoney } from "@/lib/money";
import { Button, ErrorNotice, Field, Input, Notice, Select } from "../ui";
import { MoneyInput } from "./money-input";
import type { Operation } from "./operations";

/**
 * The three money movements. Each sends an Idempotency-Key (lib/idempotency.ts): a fresh one per attempt, the same
 * one when the user retries after an unknown outcome, so a retry can never move the money twice.
 */

function useSubmission<T>() {
  const [busy, setBusy] = useState(false);
  const [error, setError] = useState<unknown>(null);
  const [result, setResult] = useState<T | null>(null);

  async function run(action: () => Promise<T>) {
    setBusy(true);
    setError(null);
    setResult(null);
    try {
      setResult(await action());
    } catch (caught) {
      setError(caught);
    } finally {
      setBusy(false);
    }
  }

  return { busy, error, result, run };
}

/** Explains an error, and when the outcome is unknown, that submitting again is safe. */
function Outcome({ error, success }: { error: unknown; success: ReactNode }) {
  return (
    <div className="grid gap-3" aria-live="polite">
      {success}
      <ErrorNotice error={error} />
      {error instanceof ApiError && error.retryable && (
        <Notice tone="warn" title="The outcome is unknown">
          Submit again unchanged: it reuses the same Idempotency-Key, so the server applies the request at most once.
        </Notice>
      )}
    </div>
  );
}

type TopUpOutcome = { topUp: TopUp; replayed: boolean };

export function TopUpForm({ walletId, keys, onDone }: { walletId: string; keys: IdempotencyKeys; onDone: () => void }) {
  const [amount, setAmount] = useState<number | null>(null);
  const { busy, error, result, run } = useSubmission<TopUpOutcome>();

  function submit(event: FormEvent) {
    event.preventDefault();
    if (amount === null) return;
    void run(async () => {
      // 202: the top-up is stored Pending; the card gateway (Partners) answers through Kafka, then Wallet credits it.
      const accepted = await sendIdempotent(keys, "top-up", { walletId, amount }, (key) => api.wallet.topUp(walletId, amount, key));
      const topUp = await waitForTopUp(api.wallet, accepted.topUpId);
      onDone();
      return { topUp, replayed: accepted.replayed };
    });
  }

  return (
    <form onSubmit={submit} className="grid gap-4">
      <p className="text-sm text-muted">
        A demo card that approves. The card is charged in the background; the wallet is credited once the gateway answers.
      </p>
      <div className="grid gap-4 sm:grid-cols-[1fr_auto] sm:items-end">
        <MoneyInput name="amount" onChange={setAmount} />
        <Button type="submit" busy={busy} disabled={amount === null}>
          Top up
        </Button>
      </div>
      <Outcome error={error} success={result && <TopUpNotice outcome={result} />} />
    </form>
  );
}

function TopUpNotice({ outcome: { topUp, replayed } }: { outcome: TopUpOutcome }) {
  if (topUp.status === "Declined") {
    return (
      <Notice tone="warn" title="Card declined">
        Nothing was charged or credited{topUp.declineReason ? ` (${topUp.declineReason})` : ""}.
      </Notice>
    );
  }
  if (topUp.status === "Pending") {
    return (
      <Notice tone="warn" title="Still processing">
        The card gateway has not answered yet. The top-up goes on in the background; the balance updates when it is
        credited. Submitting again with the same amount reuses the key and never charges twice.
      </Notice>
    );
  }
  return (
    <Notice tone="ok" title={replayed ? "Already applied" : "Topped up"}>
      {replayed
        ? `The server had this request already and replayed its answer; nothing was credited twice.`
        : `${formatMoney(topUp.amount)} added.`}
    </Notice>
  );
}

export function TransferForm({
  wallet,
  keys,
  onStarted,
}: {
  wallet: Wallet;
  keys: IdempotencyKeys;
  onStarted: (operation: Operation) => void;
}) {
  const identity = useIdentity();
  const [amount, setAmount] = useState<number | null>(null);
  const [recipient, setRecipient] = useState("");
  const { busy, error, result, run } = useSubmission<string>();
  const others = identity.profiles.filter((profile) => profile.id !== wallet.customerId);

  function submit(event: FormEvent) {
    event.preventDefault();
    const recipientId = recipient.trim();
    if (amount === null || !recipientId) return;
    void run(async () => {
      if (recipientId === wallet.customerId) {
        throw new ApiError(400, { title: "Choose another customer", detail: "You cannot send money to yourself." });
      }
      const target = await api.wallet.findWalletByCustomer(recipientId);
      if (!target) {
        throw new ApiError(404, {
          title: "No wallet for that customer",
          detail: "The recipient has no wallet yet: they must pass KYC first. Check the customer id.",
        });
      }
      const body = { fromWalletId: wallet.walletId, toWalletId: target.walletId, amount };
      const transfer = await sendIdempotent(keys, "transfer", body, (key) => api.wallet.createTransfer(body, key));
      onStarted({ kind: "transfer", id: transfer.transferId, amount, createdAt: new Date().toISOString() });
      return transfer.transferId;
    });
  }

  return (
    <form onSubmit={submit} className="grid gap-4">
      <p className="text-sm text-muted">
        The amount is held while Screening checks the transfer (limit ৳50,000.00 per transfer; sanctioned recipients are
        refused), then both wallets are posted.
      </p>
      <div className="grid gap-4 sm:grid-cols-2">
        {identity.mode === "none" && others.length > 0 ? (
          <Field label="Recipient" hint="Demo customers from this browser. Paste any customer id with “Other…”.">
            {(props) => (
              <Select {...props} value={recipient} onChange={(event) => setRecipient(event.target.value)} required>
                <option value="">Choose…</option>
                {others.map((profile) => (
                  <option key={profile.id} value={profile.id}>
                    {profile.name}
                  </option>
                ))}
              </Select>
            )}
          </Field>
        ) : (
          <Field label="Recipient customer id" hint="The recipient's KYC customer id.">
            {(props) => (
              <Input
                {...props}
                value={recipient}
                onChange={(event) => setRecipient(event.target.value)}
                placeholder="3f2c9d0e-…"
                autoComplete="off"
                spellCheck={false}
                required
              />
            )}
          </Field>
        )}
        <MoneyInput name="amount" onChange={setAmount} hint={`Available ${formatMoney(wallet.availableBalance)}`} />
      </div>
      {identity.mode === "none" && others.length > 0 && (
        <details className="text-sm">
          <summary className="cursor-pointer text-muted">Other…</summary>
          <div className="mt-3">
            <Field label="Recipient customer id">
              {(props) => (
                <Input {...props} onChange={(event) => setRecipient(event.target.value)} placeholder="3f2c9d0e-…" spellCheck={false} />
              )}
            </Field>
          </div>
        </details>
      )}
      <div>
        <Button type="submit" busy={busy} disabled={amount === null || !recipient.trim()}>
          Send
        </Button>
      </div>
      <Outcome error={error} success={result && <Notice tone="ok" title="Transfer started">Screening is checking it; follow it below.</Notice>} />
    </form>
  );
}

export function WithdrawForm({
  wallet,
  keys,
  onStarted,
}: {
  wallet: Wallet;
  keys: IdempotencyKeys;
  onStarted: (operation: Operation) => void;
}) {
  const [amount, setAmount] = useState<number | null>(null);
  const [bankAccountRef, setBankAccountRef] = useState("");
  const { busy, error, result, run } = useSubmission<string>();

  function submit(event: FormEvent) {
    event.preventDefault();
    const reference = bankAccountRef.trim();
    if (amount === null || !reference) return;
    void run(async () => {
      const body = { walletId: wallet.walletId, amount, bankAccountRef: reference };
      const withdrawal = await sendIdempotent(keys, "withdrawal", body, (key) => api.wallet.createWithdrawal(body, key));
      onStarted({ kind: "withdrawal", id: withdrawal.withdrawalId, amount, createdAt: new Date().toISOString() });
      return withdrawal.withdrawalId;
    });
  }

  return (
    <form onSubmit={submit} className="grid gap-4">
      <p className="text-sm text-muted">
        The amount is held while Payout calls the (fake, unreliable) bank. If the bank fails, the hold is released.
      </p>
      <div className="grid gap-4 sm:grid-cols-2">
        <Field
          label="Bank account reference"
          hint="Demo: a reference starting FAIL- is always declined; FLAKY- fails a few times, then succeeds."
        >
          {(props) => (
            <Input
              {...props}
              value={bankAccountRef}
              onChange={(event) => setBankAccountRef(event.target.value)}
              placeholder="ACC-0001"
              autoComplete="off"
              maxLength={64}
              required
            />
          )}
        </Field>
        <MoneyInput name="amount" onChange={setAmount} hint={`Available ${formatMoney(wallet.availableBalance)}`} />
      </div>
      <div>
        <Button type="submit" busy={busy} disabled={amount === null || !bankAccountRef.trim()}>
          Withdraw
        </Button>
      </div>
      <Outcome error={error} success={result && <Notice tone="ok" title="Withdrawal started">The bank payout is under way; follow it below.</Notice>} />
    </form>
  );
}
