"use client";

import { isSentBy, type Transfer, type Withdrawal } from "@/lib/api/wallet";
import { outcomeWord, topUpSaga, transferSaga, withdrawalSaga, type Saga } from "@/lib/saga";
import { SagaLine } from "../saga-line";
import { Badge, Money, MoneyChip, formatClock, tintOf } from "../ui";
import type { TopUpTrack } from "./money-forms";

interface Train {
  key: string;
  saga: Saga;
  amount: number;
  at: string;
  reason?: string | null;
}

/**
 * The live line: the newest operation still in flight (or, when none is, the newest one that ended), drawn
 * with its steps. It moves as the history lists re-read the operation and as the top-up form reports its steps.
 * The operation the Move money board already shows (`hide`) is left out, so the same line is never drawn twice.
 */
export function LiveLine({
  walletId,
  topUp,
  transfers,
  withdrawals,
  hide,
}: {
  walletId: string;
  topUp: TopUpTrack | null;
  transfers: Transfer[] | undefined;
  withdrawals: Withdrawal[] | undefined;
  /** A train key (`transfer:{id}`), or a kind's wildcard (`top-up:*`). */
  hide?: string | null;
}) {
  const trains: Train[] = [
    ...(topUp ? [{ key: `top-up:${topUp.topUpId ?? "new"}`, saga: topUpSaga(topUp.phase), amount: topUp.amount, at: topUp.startedAt }] : []),
    ...(transfers ?? []).slice(0, 5).map((transfer) => ({
      key: `transfer:${transfer.transferId}`,
      saga: transferSaga(transfer.status, isSentBy(transfer, walletId)),
      amount: transfer.amount,
      at: transfer.createdOn,
      reason: transfer.rejectionReason,
    })),
    ...(withdrawals ?? []).slice(0, 5).map((withdrawal) => ({
      key: `withdrawal:${withdrawal.withdrawalId}`,
      saga: withdrawalSaga(withdrawal.status),
      amount: withdrawal.amount,
      at: withdrawal.createdOn,
      reason: withdrawal.failureReason,
    })),
  ].filter((train) => !hide || (hide.endsWith(":*") ? !train.key.startsWith(hide.slice(0, -1)) : train.key !== hide));
  const newestFirst = (a: Train, b: Train) => Date.parse(b.at) - Date.parse(a.at);
  const running = trains.filter((train) => train.saga.outcome === "running").sort(newestFirst);
  const train = running[0] ?? [...trains].sort(newestFirst)[0];

  return (
    <section data-card aria-label="Live line" className="card-shadow rounded-card bg-card p-5 sm:p-6">
      {train ? (
        <>
          <div className="flex flex-wrap items-center gap-x-4 gap-y-3">
            <MoneyChip tint={tintOf(train.saga.line)} />
            <div className="min-w-0 flex-1 basis-36">
              <h2 className="text-[1.1875rem] font-bold leading-tight tracking-tight">{train.saga.name}</h2>
              <p className="text-[0.9375rem] text-fg-3">{formatClock(train.at)}</p>
            </div>
            <Money minor={train.amount} className="text-2xl font-bold tracking-tight" />
            <Badge tone={train.saga.outcome === "failed" ? "bad" : train.saga.outcome === "arrived" ? "ok" : "warn"}>{outcomeWord(train.saga.outcome)}</Badge>
          </div>
          <SagaLine key={train.key} saga={train.saga} className="mt-4" />
          {train.reason && (
            <p className="mt-4 text-[0.9375rem] text-fg-2">
              Stopped by <code className="font-mono text-alert-text">{train.reason}</code>
            </p>
          )}
        </>
      ) : (
        <>
          <h2 className="text-[1.1875rem] font-bold leading-tight tracking-tight">{hide ? "Running under Move money" : "Nothing in progress"}</h2>
          <p className="mt-1.5 max-w-[60ch] leading-relaxed text-fg-2">
            {hide
              ? "Follow the operation you just sent there. Earlier ones come back here."
              : "Top up, send or withdraw: each operation shows its steps here, as the backend reports them."}
          </p>
        </>
      )}
    </section>
  );
}
