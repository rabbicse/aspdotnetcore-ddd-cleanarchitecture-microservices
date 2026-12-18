"use client";

import { isSentBy, type Transfer, type Withdrawal } from "@/lib/api/wallet";
import { outcomeWord, topUpSaga, transferSaga, withdrawalSaga, type Saga } from "@/lib/saga";
import { SagaLine } from "../saga-line";
import { Badge, LineChip, Money, formatClock } from "../ui";
import type { TopUpTrack } from "./money-forms";

interface Train {
  key: string;
  saga: Saga;
  amount: number;
  at: string;
  reason?: string | null;
}

/**
 * The live line: the newest operation still in flight (or, when none is, the newest one at its terminus), drawn
 * with its stations. It moves as the history lists re-read the operation and as the top-up form reports its steps.
 */
export function LiveLine({
  walletId,
  topUp,
  transfers,
  withdrawals,
}: {
  walletId: string;
  topUp: TopUpTrack | null;
  transfers: Transfer[] | undefined;
  withdrawals: Withdrawal[] | undefined;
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
  ];
  const newestFirst = (a: Train, b: Train) => Date.parse(b.at) - Date.parse(a.at);
  const running = trains.filter((train) => train.saga.outcome === "running").sort(newestFirst);
  const train = running[0] ?? [...trains].sort(newestFirst)[0];

  return (
    <section data-card aria-labelledby="live-line-title" className="flex flex-col rounded-xl border border-rule bg-panel p-6 sm:p-7">
      <div className="flex flex-wrap items-center justify-between gap-3">
        <h2 id="live-line-title" className="signage text-sm font-bold">
          Live line
        </h2>
        {train && <Badge tone={train.saga.outcome === "failed" ? "bad" : train.saga.outcome === "arrived" ? "ok" : "warn"}>{outcomeWord(train.saga.outcome)}</Badge>}
      </div>
      {train ? (
        <div className="mt-5 flex flex-1 flex-col gap-6">
          <div className="flex flex-wrap items-baseline justify-between gap-x-6 gap-y-1">
            <p className="flex items-center gap-3 text-lg font-bold">
              <LineChip line={train.saga.line} className="w-6" />
              {train.saga.name}
            </p>
            <p className="text-[0.95rem] text-porcelain-2">
              <Money minor={train.amount} className="text-2xl font-bold text-porcelain" />
              <span className="ml-3 tabular-nums">{formatClock(train.at)}</span>
            </p>
          </div>
          <div className="flex flex-1 items-center">
            <SagaLine key={train.key} saga={train.saga} />
          </div>
          {train.reason && (
            <p className="text-sm text-porcelain-2">
              Stopped by <code className="font-mono text-alert-text">{train.reason}</code>
            </p>
          )}
        </div>
      ) : (
        <div className="mt-5 flex flex-1 flex-col justify-center gap-4">
          <EmptyLine />
          <p className="max-w-[52ch] text-sm leading-relaxed text-porcelain-2">
            No operation on the line yet. Top up, send or withdraw below: each one runs here station by station, as the
            backend reports it.
          </p>
        </div>
      )}
    </section>
  );
}

/** A quiet line with no train: three dim stations. */
function EmptyLine() {
  return (
    <svg aria-hidden viewBox="0 0 300 24" className="h-6 w-full max-w-sm">
      <path d="M10 12h280" stroke="var(--porcelain-4)" strokeWidth="2" />
      {[10, 150, 290].map((cx) => (
        <circle key={cx} cx={cx} cy="12" r="6" fill="var(--panel)" stroke="var(--porcelain-4)" strokeWidth="3" />
      ))}
    </svg>
  );
}
