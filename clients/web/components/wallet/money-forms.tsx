"use client";

import { useEffect, useState, type FormEvent, type ReactNode } from "react";
import { api } from "@/lib/api";
import { ApiError } from "@/lib/api/http";
import { isFinalTransfer, waitForTopUp, type TopUp, type TopUpStatus, type Transfer, type Wallet, type Withdrawal } from "@/lib/api/wallet";
import { useIdentity } from "@/lib/client/identity";
import { sendIdempotent, type IdempotencyKeys } from "@/lib/idempotency";
import { formatMoney } from "@/lib/money";
import { topUpSaga, transferSaga, withdrawalSaga, type SagaOutcome } from "@/lib/saga";
import { ArrivalBoard } from "../arrival-board";
import { Button, ErrorNotice, Field, Input, Notice, Select, ShortId } from "../ui";
import { MoneyInput } from "./money-input";

/**
 * The three money movements. Each sends an Idempotency-Key (lib/idempotency.ts): a fresh one per attempt, the same
 * one when the user retries after an unknown outcome, so a retry can never move the money twice. Below each form, the
 * operation's board follows it; at its end the board replaces the form (one outcome owns the panel) until
 * the user starts another one.
 */

/** The operation a form's arrival board shows, so the wallet's live line does not draw it twice. */
export interface BoardState {
  /** The live line's key for it: `top-up:*`, `transfer:{id}`, `withdrawal:{id}`. */
  key: string;
  outcome: SagaOutcome;
}

/** Tells the page which operation the board shows (null: none), and that it shows none once the form unmounts. */
function useReportBoard(onBoard: ((board: BoardState | null) => void) | undefined, key: string | null, outcome: SagaOutcome) {
  useEffect(() => {
    if (!onBoard) return;
    onBoard(key ? { key, outcome } : null);
  }, [onBoard, key, outcome]);
  useEffect(() => () => onBoard?.(null), [onBoard]);
}

/** The terminus: the board alone, and the way back to the form. */
function Terminus({ again, onAgain, children }: { again: string; onAgain: () => void; children: ReactNode }) {
  return (
    <div className="grid gap-6">
      {children}
      <div>
        <Button onClick={onAgain}>{again}</Button>
      </div>
    </div>
  );
}

const under = "border-t border-rule pt-6";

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

  return { busy, error, result, run, clear: () => setResult(null) };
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

const clock = (iso: string) => new Date(iso).toLocaleTimeString(undefined, { hour: "2-digit", minute: "2-digit", second: "2-digit" });

/** What the wallet's live line needs to know about a top-up this page sent. */
export interface TopUpTrack {
  phase: "requested" | TopUpStatus;
  amount: number;
  startedAt: string;
  topUpId?: string;
}

type TopUpOutcome = { topUp: TopUp; replayed: boolean };

export function TopUpForm({
  walletId,
  keys,
  onDone,
  onTrack,
  onBoard,
}: {
  walletId: string;
  keys: IdempotencyKeys;
  onDone: () => void;
  /** Each step of the top-up, for the live line. */
  onTrack?: (track: TopUpTrack | null) => void;
  onBoard?: (board: BoardState | null) => void;
}) {
  const [amount, setAmount] = useState<number | null>(null);
  const [track, setTrack] = useState<TopUpTrack | null>(null);
  const { busy, error, result, run, clear } = useSubmission<TopUpOutcome>();
  const shown = result ? result.topUp.status : busy && track ? (track.phase === "requested" ? "requested" : "Pending") : null;
  useReportBoard(onBoard, shown ? "top-up:*" : null, topUpSaga(shown ?? "requested").outcome);

  const report = (next: TopUpTrack | null) => {
    setTrack(next);
    onTrack?.(next);
  };

  function submit(event: FormEvent) {
    event.preventDefault();
    if (amount === null) return;
    const started: TopUpTrack = { phase: "requested", amount, startedAt: new Date().toISOString() };
    report(started);
    void run(async () => {
      try {
        // 202: the top-up is stored Pending; the card gateway (Partners) answers through Kafka, then Wallet credits it.
        const accepted = await sendIdempotent(keys, "top-up", { walletId, amount }, (key) => api.wallet.topUp(walletId, amount, key));
        report({ ...started, phase: accepted.status, topUpId: accepted.topUpId });
        const topUp = await waitForTopUp(api.wallet, accepted.topUpId);
        report({ ...started, phase: topUp.status, topUpId: topUp.topUpId });
        onDone();
        return { topUp, replayed: accepted.replayed };
      } catch (caught) {
        report(null);
        throw caught;
      }
    });
  }

  if (result && result.topUp.status !== "Pending") {
    return (
      <Terminus again="New top-up" onAgain={clear}>
        <TopUpBoard outcome={result} startedAt={track?.startedAt} />
      </Terminus>
    );
  }

  return (
    <form onSubmit={submit} className="grid gap-5">
      <p className="max-w-[68ch] text-[0.9375rem] leading-relaxed text-fg-2">
        A demo card that approves. The card is charged in the background; the wallet is credited once the gateway answers.
      </p>
      <div className="grid gap-4 @[36rem]:grid-cols-[minmax(0,20rem)_auto] @[36rem]:items-end">
        <MoneyInput name="amount" onChange={setAmount} />
        <Button type="submit" busy={busy} disabled={amount === null}>
          Top up
        </Button>
      </div>
      <Outcome
        error={error}
        success={
          result ? (
            <TopUpBoard outcome={result} startedAt={track?.startedAt} className={under} />
          ) : (
            busy &&
            track && (
              <ArrivalBoard
                saga={topUpSaga(track.phase === "requested" ? "requested" : "Pending")}
                headline={track.phase === "requested" ? "Sending the top-up" : "Charging the card"}
                amount={track.amount}
                detail="Wallet stored the top-up as Pending and asked the card gateway over Kafka. The balance changes only when it is credited."
                meta={<>Top-up requested {clock(track.startedAt)}</>}
                className={under}
              />
            )
          )
        }
      />
    </form>
  );
}

function TopUpBoard({ outcome: { topUp, replayed }, startedAt, className }: { outcome: TopUpOutcome; startedAt?: string; className?: string }) {
  const meta = (
    <>
      Top-up <ShortId value={topUp.topUpId} />
      {startedAt && <span>requested {clock(startedAt)}</span>}
    </>
  );
  if (topUp.status === "Declined") {
    return (
      <ArrivalBoard
        saga={topUpSaga("Declined")}
        headline="Card declined"
        amount={topUp.amount}
        detail={<>Nothing was charged or credited{topUp.declineReason ? "" : "."}</>}
        reason={topUp.declineReason}
        meta={meta}
        className={className}
      />
    );
  }
  if (topUp.status === "Pending") {
    return (
      <ArrivalBoard
        saga={topUpSaga("Pending")}
        headline="Still processing"
        amount={topUp.amount}
        detail="The card gateway has not answered yet. The top-up goes on in the background; the balance updates when it is credited. Submitting again with the same amount reuses the key and never charges twice."
        meta={meta}
        className={className}
      />
    );
  }
  return (
    <ArrivalBoard
      saga={topUpSaga("Completed")}
      headline={replayed ? "Already applied" : "Topped up"}
      amount={topUp.amount}
      detail={
        replayed
          ? "The server had this request already and replayed its answer; nothing was credited twice."
          : `${formatMoney(topUp.amount)} added.`
      }
      meta={meta}
      className={className}
    />
  );
}

interface Started {
  id: string;
  amount: number;
  startedAt: string;
}

export function TransferForm({
  wallet,
  keys,
  onStarted,
  follow,
  onBoard,
}: {
  wallet: Wallet;
  keys: IdempotencyKeys;
  /** The transfer or withdrawal was accepted (202): the history lists re-read and follow it. */
  onStarted: () => void;
  /** The wallet's transfers as the history reads them: the started transfer's state comes from there. */
  follow?: Transfer[];
  onBoard?: (board: BoardState | null) => void;
}) {
  const identity = useIdentity();
  const [amount, setAmount] = useState<number | null>(null);
  const [recipient, setRecipient] = useState("");
  const { busy, error, result, run, clear } = useSubmission<Started>();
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
      onStarted();
      return { id: transfer.transferId, amount, startedAt: new Date().toISOString() };
    });
  }

  const followed = result ? follow?.find((transfer) => transfer.transferId === result.id) : undefined;
  const status = followed?.status ?? "Screening";
  useReportBoard(onBoard, result ? `transfer:${result.id}` : null, transferSaga(status).outcome);

  const board = result && (
    <ArrivalBoard
      saga={transferSaga(status)}
      headline={status === "Completed" ? "Transfer completed" : status === "Rejected" ? "Transfer rejected" : status === "Settling" ? "Posting the transfer" : "Screening the transfer"}
      amount={result.amount}
      detail={
        status === "Completed"
          ? "Screening cleared it; both wallets are posted."
          : status === "Rejected"
            ? "Screening stopped it. The hold is released: nothing left your wallet."
            : status === "Settling"
              ? "Screening cleared it; the amount left your wallet and is on its way to the recipient's."
              : "The amount is held while Screening checks it; follow it here or in the list of transfers."
      }
      reason={followed?.rejectionReason}
      meta={
        <>
          <span>Transfer started {clock(result.startedAt)}</span>
          <ShortId value={result.id} />
        </>
      }
      className={!isFinalTransfer(status) ? under : undefined}
    />
  );
  if (board && isFinalTransfer(status)) {
    return (
      <Terminus again="New transfer" onAgain={clear}>
        {board}
      </Terminus>
    );
  }

  return (
    <form onSubmit={submit} className="grid gap-5">
      <p className="max-w-[68ch] text-[0.9375rem] leading-relaxed text-fg-2">
        The amount is held while Screening checks the transfer (limit ৳50,000.00 per transfer; sanctioned recipients are
        refused), then both wallets are posted.
      </p>
      <div className="grid gap-4 @[36rem]:grid-cols-2">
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
                className="font-mono text-sm"
                required
              />
            )}
          </Field>
        )}
        <MoneyInput name="amount" onChange={setAmount} hint={`Available ${formatMoney(wallet.availableBalance)}`} />
      </div>
      {identity.mode === "none" && others.length > 0 && (
        <details className="text-sm">
          <summary className="w-fit cursor-pointer py-2.5 leading-6 rounded text-fg-2 hover:text-fg">Other…</summary>
          <div className="mt-3 max-w-md">
            <Field label="Recipient customer id">
              {(props) => (
                <Input
                  {...props}
                  onChange={(event) => setRecipient(event.target.value)}
                  placeholder="3f2c9d0e-…"
                  spellCheck={false}
                  className="font-mono text-sm"
                />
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
      <Outcome error={error} success={board} />
    </form>
  );
}

export function WithdrawForm({
  wallet,
  keys,
  onStarted,
  follow,
  onBoard,
}: {
  wallet: Wallet;
  keys: IdempotencyKeys;
  /** The transfer or withdrawal was accepted (202): the history lists re-read and follow it. */
  onStarted: () => void;
  /** The wallet's withdrawals as the history reads them: the started withdrawal's state comes from there. */
  follow?: Withdrawal[];
  onBoard?: (board: BoardState | null) => void;
}) {
  const [amount, setAmount] = useState<number | null>(null);
  const [bankAccountRef, setBankAccountRef] = useState("");
  const { busy, error, result, run, clear } = useSubmission<Started & { reference: string }>();

  function submit(event: FormEvent) {
    event.preventDefault();
    const reference = bankAccountRef.trim();
    if (amount === null || !reference) return;
    void run(async () => {
      const body = { walletId: wallet.walletId, amount, bankAccountRef: reference };
      const withdrawal = await sendIdempotent(keys, "withdrawal", body, (key) => api.wallet.createWithdrawal(body, key));
      onStarted();
      return { id: withdrawal.withdrawalId, amount, reference, startedAt: new Date().toISOString() };
    });
  }

  const followed = result ? follow?.find((withdrawal) => withdrawal.withdrawalId === result.id) : undefined;
  const status = followed?.status ?? "PayoutPending";
  useReportBoard(onBoard, result ? `withdrawal:${result.id}` : null, withdrawalSaga(status).outcome);

  const board = result && (
    <ArrivalBoard
      saga={withdrawalSaga(status)}
      headline={status === "Completed" ? "Paid out" : status === "Failed" ? "Withdrawal failed" : "Paying out"}
      amount={result.amount}
      detail={
        status === "Completed"
          ? `The bank accepted the payment to ${result.reference}.`
          : status === "Failed"
            ? "The bank refused the payment. The hold is released: the money stays in your wallet."
            : `The amount is held while Payout pays ${result.reference}; a slow or flaky bank is retried with backoff.`
      }
      reason={followed?.failureReason}
      meta={
        <>
          <span>Withdrawal started {clock(result.startedAt)}</span>
          <ShortId value={result.id} />
        </>
      }
      className={status === "PayoutPending" ? under : undefined}
    />
  );
  if (board && status !== "PayoutPending") {
    return (
      <Terminus again="New withdrawal" onAgain={clear}>
        {board}
      </Terminus>
    );
  }

  return (
    <form onSubmit={submit} className="grid gap-5">
      <p className="max-w-[68ch] text-[0.9375rem] leading-relaxed text-fg-2">
        The amount is held while Payout calls the (fake, unreliable) bank. If the bank fails, the hold is released.
      </p>
      <div className="grid gap-4 @[36rem]:grid-cols-2">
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
              className="font-mono text-sm"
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
      <Outcome error={error} success={board} />
    </form>
  );
}
