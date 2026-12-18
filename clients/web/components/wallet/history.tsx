"use client";

import type { ReactNode } from "react";
import type { LedgerEntry, Transfer, Withdrawal } from "@/lib/api/wallet";
import { isSentBy } from "@/lib/api/wallet";
import type { History } from "@/lib/client/use-history";
import { Button, Card, ErrorNotice, Money, ShortId, Spinner, StatusBadge, cx, formatTime } from "../ui";

/**
 * The wallet's history, read from Wallet (GET .../transfers, .../withdrawals, .../ledger), newest first. In-progress
 * transfers and withdrawals are re-read until they end (use-history.ts); "Load more" fetches older ones.
 */

export function TransfersCard({ walletId, history }: { walletId: string; history: History<Transfer> }) {
  return (
    <Card title="Transfers" actions={<span className="text-xs text-muted">Sent and received, newest first</span>}>
      <HistoryBody history={history} what="transfers" empty="No transfers yet. Send money from the Send tab.">
        {(items) => (
          <ul aria-label="Transfers" className="divide-y divide-border">
            {items.map((transfer) => (
              <TransferRow key={transfer.transferId} transfer={transfer} walletId={walletId} />
            ))}
          </ul>
        )}
      </HistoryBody>
    </Card>
  );
}

function TransferRow({ transfer, walletId }: { transfer: Transfer; walletId: string }) {
  const sent = isSentBy(transfer, walletId);
  return (
    <OperationRow
      label={sent ? "Transfer sent" : "Transfer received"}
      counterpart={
        <>
          {sent ? "to" : "from"} <ShortId value={sent ? transfer.toWalletId : transfer.fromWalletId} />
        </>
      }
      amount={transfer.amount}
      status={transfer.status}
      inProgress={transfer.status === "Screening"}
      reason={transfer.rejectionReason}
      id={transfer.transferId}
      createdOn={transfer.createdOn}
    />
  );
}

export function WithdrawalsCard({ history }: { history: History<Withdrawal> }) {
  return (
    <Card title="Withdrawals" actions={<span className="text-xs text-muted">To your bank, newest first</span>}>
      <HistoryBody history={history} what="withdrawals" empty="No withdrawals yet.">
        {(items) => (
          <ul aria-label="Withdrawals" className="divide-y divide-border">
            {items.map((withdrawal) => (
              <OperationRow
                key={withdrawal.withdrawalId}
                label="Withdrawal"
                amount={withdrawal.amount}
                status={withdrawal.status}
                inProgress={withdrawal.status === "PayoutPending"}
                reason={withdrawal.failureReason}
                id={withdrawal.withdrawalId}
                createdOn={withdrawal.createdOn}
              />
            ))}
          </ul>
        )}
      </HistoryBody>
    </Card>
  );
}

function OperationRow({
  label,
  counterpart,
  amount,
  status,
  inProgress,
  reason,
  id,
  createdOn,
}: {
  label: string;
  counterpart?: ReactNode;
  amount: number;
  status: string;
  inProgress: boolean;
  reason?: string | null;
  id: string;
  createdOn: string;
}) {
  return (
    <li className="flex flex-wrap items-center gap-x-4 gap-y-1 py-3 text-sm">
      <span className="w-36 font-medium">{label}</span>
      <Money minor={amount} className="w-28 font-medium" />
      <span className="flex items-center gap-2" aria-live="polite">
        <StatusBadge status={status} />
        {inProgress && <Spinner />}
      </span>
      {reason && <span className="text-muted">{reason}</span>}
      <span className="ml-auto flex items-center gap-3 text-xs text-muted">
        {counterpart && <span>{counterpart}</span>}
        <ShortId value={id} />
        {formatTime(createdOn)}
      </span>
    </li>
  );
}

export function LedgerCard({ history }: { history: History<LedgerEntry> }) {
  const shown = history.items?.length ?? 0;
  return (
    <Card title="Ledger" actions={<span className="text-xs text-muted">{shown > 0 ? `Newest ${shown} entries` : "Newest first"}</span>}>
      <HistoryBody history={history} what="ledger entries" empty="No entries yet. Top up to get started.">
        {(items) => (
          <div className="-mx-2 overflow-x-auto">
            <table className="w-full text-sm">
              <caption className="sr-only">Ledger entries, newest first</caption>
              <thead>
                <tr className="text-left text-xs text-muted">
                  <th scope="col" className="px-2 py-2 font-medium">When</th>
                  <th scope="col" className="px-2 py-2 font-medium">Kind</th>
                  <th scope="col" className="px-2 py-2 font-medium">Posting</th>
                  <th scope="col" className="px-2 py-2 text-right font-medium">Amount</th>
                </tr>
              </thead>
              <tbody className="divide-y divide-border">
                {items.map((entry) => (
                  <tr key={entry.entryId}>
                    <td className="whitespace-nowrap px-2 py-2 text-muted">{formatTime(entry.createdOn)}</td>
                    <td className="px-2 py-2">{humanize(entry.kind)}</td>
                    <td className="px-2 py-2"><ShortId value={entry.postingId} /></td>
                    <td className={cx("px-2 py-2 text-right font-medium", entry.amount < 0 ? "text-bad" : "text-ok")}>
                      {entry.amount > 0 && "+"}
                      <Money minor={entry.amount} />
                    </td>
                  </tr>
                ))}
              </tbody>
            </table>
          </div>
        )}
      </HistoryBody>
    </Card>
  );
}

/** Loading, error, empty, the items, then "Load more" while there may be more. */
function HistoryBody<T>({
  history,
  what,
  empty,
  children,
}: {
  history: History<T>;
  what: string;
  empty: string;
  children: (items: T[]) => ReactNode;
}) {
  const { items } = history;
  return (
    <>
      {history.loading && <Spinner label="Loading…" />}
      {history.error && <ErrorNotice error={history.error} />}
      {items && items.length === 0 && <p className="text-sm text-muted">{empty}</p>}
      {items && items.length > 0 && children(items)}
      {history.loadMoreError && (
        <div className="mt-3">
          <ErrorNotice error={history.loadMoreError} />
        </div>
      )}
      {items && history.hasMore && (
        <div className="mt-4">
          <Button type="button" variant="secondary" busy={history.loadingMore} onClick={history.loadMore} aria-label={`Load more ${what}`}>
            Load more
          </Button>
        </div>
      )}
    </>
  );
}

/** "TransferIn" / "transfer-in" → "Transfer in". */
function humanize(kind: string): string {
  const words = kind.replace(/[-_]/g, " ").replace(/([a-z])([A-Z])/g, "$1 $2").toLowerCase();
  return words.charAt(0).toUpperCase() + words.slice(1);
}
