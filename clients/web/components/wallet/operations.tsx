"use client";

import { useEffect, useRef } from "react";
import { api } from "@/lib/api";
import { isFinalTransfer, isFinalWithdrawal } from "@/lib/api/wallet";
import { usePoll } from "@/lib/client/use-poll";
import { Card, Money, ShortId, Spinner, StatusBadge, formatTime } from "../ui";

/** A transfer or withdrawal started from this browser; its status is polled until the saga ends. */
export interface Operation {
  kind: "transfer" | "withdrawal";
  id: string;
  amount: number;
  createdAt: string;
}

interface Progress {
  status: string;
  reason?: string | null;
  final: boolean;
}

async function loadProgress(operation: Operation): Promise<Progress> {
  if (operation.kind === "transfer") {
    const transfer = await api.wallet.getTransfer(operation.id);
    return { status: transfer.status, reason: transfer.rejectionReason, final: isFinalTransfer(transfer.status) };
  }
  const withdrawal = await api.wallet.getWithdrawal(operation.id);
  return { status: withdrawal.status, reason: withdrawal.failureReason, final: isFinalWithdrawal(withdrawal.status) };
}

export function Operations({ operations, onSettled }: { operations: Operation[]; onSettled: () => void }) {
  return (
    <Card title="Recent transfers and withdrawals">
      <ul className="divide-y divide-border">
        {operations.map((operation) => (
          <OperationRow key={operation.id} operation={operation} onSettled={onSettled} />
        ))}
      </ul>
    </Card>
  );
}

function OperationRow({ operation, onSettled }: { operation: Operation; onSettled: () => void }) {
  const progress = usePoll(`operation:${operation.id}`, () => loadProgress(operation), {
    intervalMs: 2000,
    until: (value) => value.final,
  });

  // When the saga ends, the balance and the ledger change: reload them once.
  const status = progress.data?.status;
  const final = progress.data?.final ?? false;
  const announced = useRef<string | null>(null);
  useEffect(() => {
    if (final && status && announced.current !== null && announced.current !== status) onSettled();
    announced.current = status ?? null;
  }, [final, status, onSettled]);

  return (
    <li className="flex flex-wrap items-center gap-x-4 gap-y-1 py-3 text-sm">
      <span className="w-24 font-medium">{operation.kind === "transfer" ? "Transfer" : "Withdrawal"}</span>
      <Money minor={operation.amount} className="w-28 font-medium" />
      <span className="flex items-center gap-2" aria-live="polite">
        {progress.data ? <StatusBadge status={progress.data.status} /> : <Spinner />}
        {progress.data && !progress.data.final && <Spinner />}
      </span>
      {progress.data?.reason && <span className="text-muted">{progress.data.reason}</span>}
      <span className="ml-auto flex items-center gap-3 text-xs text-muted">
        <ShortId value={operation.id} />
        {formatTime(operation.createdAt)}
      </span>
    </li>
  );
}
