"use client";

import type { ReactNode } from "react";
import type { LedgerEntry, Transfer, Withdrawal } from "@/lib/api/wallet";
import { isSentBy } from "@/lib/api/wallet";
import type { History } from "@/lib/client/use-history";
import { useWalletNames } from "@/lib/client/use-wallet-names";
import type { Line } from "@/lib/devbus";
import { transferSaga, withdrawalSaga, type Saga } from "@/lib/saga";
import { AlertIcon } from "../icons";
import { SagaLine } from "../saga-line";
import { Button, Card, ErrorNotice, LineChip, Money, ShortId, StatusBadge, cx, formatClock, formatTime } from "../ui";

/**
 * The wallet's history as a departures board, read from Wallet (GET .../transfers, .../withdrawals, .../ledger),
 * newest first. In-progress transfers and withdrawals are re-read until they end (use-history.ts); "Load more"
 * fetches older ones.
 */

export function TransfersCard({ walletId, history }: { walletId: string; history: History<Transfer> }) {
  const names = useWalletNames();
  return (
    <Card title="Transfers" actions={<span className="text-[0.8125rem] text-porcelain-3">Sent and received, newest first</span>}>
      <HistoryBody history={history} what="transfers" empty="No transfers yet. Send money from the Send tab.">
        {(items) => (
          <ul aria-label="Transfers" className="divide-y divide-rule">
            {items.map((transfer) => (
              <TransferRow key={transfer.transferId} transfer={transfer} walletId={walletId} names={names} />
            ))}
          </ul>
        )}
      </HistoryBody>
    </Card>
  );
}

function TransferRow({ transfer, walletId, names }: { transfer: Transfer; walletId: string; names: ReadonlyMap<string, string> }) {
  const sent = isSentBy(transfer, walletId);
  const other = sent ? transfer.toWalletId : transfer.fromWalletId;
  const name = names.get(other);
  return (
    <DepartureRow
      line={sent ? "out" : "in"}
      label={sent ? "Transfer sent" : "Transfer received"}
      counterpart={
        <>
          {sent ? "to" : "from"}{" "}
          {name ? (
            <span title={other} className="font-semibold text-porcelain-2">
              {name}
            </span>
          ) : (
            <ShortId value={other} />
          )}
        </>
      }
      amount={transfer.amount}
      status={transfer.status}
      saga={transferSaga(transfer.status, sent)}
      reason={transfer.rejectionReason}
      createdOn={transfer.createdOn}
    />
  );
}

export function WithdrawalsCard({ history }: { history: History<Withdrawal> }) {
  return (
    <Card title="Withdrawals" actions={<span className="text-[0.8125rem] text-porcelain-3">To your bank, newest first</span>}>
      <HistoryBody history={history} what="withdrawals" empty="No withdrawals yet.">
        {(items) => (
          <ul aria-label="Withdrawals" className="divide-y divide-rule">
            {items.map((withdrawal) => (
              <DepartureRow
                key={withdrawal.withdrawalId}
                line="bank"
                label="Withdrawal"
                counterpart={
                  <>
                    to bank <ShortId value={withdrawal.withdrawalId} />
                  </>
                }
                amount={withdrawal.amount}
                status={withdrawal.status}
                saga={withdrawalSaga(withdrawal.status)}
                reason={withdrawal.failureReason}
                createdOn={withdrawal.createdOn}
              />
            ))}
          </ul>
        )}
      </HistoryBody>
    </Card>
  );
}

/** One departure: line chip, what and with whom, the line in miniature, amount, status, time; a reason as a service alert. */
function DepartureRow({
  line,
  label,
  counterpart,
  amount,
  status,
  saga,
  reason,
  createdOn,
}: {
  line: Line;
  label: string;
  counterpart: ReactNode;
  amount: number;
  status: string;
  saga: Saga;
  reason?: string | null;
  createdOn: string;
}) {
  return (
    <li className="grid grid-cols-[auto_minmax(0,1fr)_auto] items-center gap-x-4 gap-y-2 py-3.5 md:grid-cols-[auto_minmax(0,1fr)_auto_8rem_8.5rem_4rem]">
      <LineChip line={line} className="w-6" />
      <div className="min-w-0">
        <p className="font-semibold leading-tight">{label}</p>
        <p className="mt-0.5 truncate text-[0.8125rem] text-porcelain-3">{counterpart}</p>
      </div>
      <SagaLine saga={saga} size="compact" className="hidden md:block" />
      <Money minor={amount} className="text-right text-[1.05rem] font-bold" />
      <span className="col-start-2 flex items-center gap-3 md:col-start-auto" aria-live="polite">
        <StatusBadge status={status} />
      </span>
      <time dateTime={createdOn} title={formatTime(createdOn)} className="col-start-3 text-right text-[0.8125rem] tabular-nums text-porcelain-3 md:col-start-auto">
        {formatClock(createdOn)}
      </time>
      {reason && (
        <p className="col-span-full col-start-2 flex items-center gap-2 text-[0.8125rem] md:col-start-2">
          <AlertIcon className="size-4 shrink-0 text-alert-text" />
          <span className="font-semibold text-alert-text">Service alert</span>
          <code className="font-mono text-porcelain-2">{reason}</code>
        </p>
      )}
    </li>
  );
}

const ledgerLine = (entry: LedgerEntry): Line =>
  entry.kind === "TopUp" ? "in" : entry.kind === "Withdrawal" ? "bank" : entry.amount < 0 ? "out" : "in";

export function LedgerCard({ history }: { history: History<LedgerEntry> }) {
  const shown = history.items?.length ?? 0;
  return (
    <Card
      title="Ledger"
      actions={<span className="text-[0.8125rem] text-porcelain-3">{shown > 0 ? `Newest ${shown} entries` : "Newest first"}</span>}
    >
      <HistoryBody history={history} what="ledger entries" empty="No entries yet. Top up to get started.">
        {(items) => (
          <div className="-mx-2 overflow-x-auto">
            <table className="w-full text-sm">
              <caption className="sr-only">Ledger entries, newest first</caption>
              <thead>
                <tr className="signage text-left text-[0.6875rem] text-porcelain-3">
                  <th scope="col" className="px-2 pb-2 font-bold">When</th>
                  <th scope="col" className="px-2 pb-2 font-bold">Kind</th>
                  <th scope="col" className="hidden px-2 pb-2 font-bold sm:table-cell">Posting</th>
                  <th scope="col" className="px-2 pb-2 text-right font-bold">Amount</th>
                </tr>
              </thead>
              <tbody className="divide-y divide-rule border-t border-rule">
                {items.map((entry) => (
                  <tr key={entry.entryId} className="transition-colors hover:bg-panel-raised">
                    <td className="px-2 py-2.5 tabular-nums text-porcelain-3 sm:whitespace-nowrap">{formatTime(entry.createdOn)}</td>
                    <td className="px-2 py-2.5">
                      <span className="inline-flex items-center gap-2.5 whitespace-nowrap">
                        <LineChip line={ledgerLine(entry)} className="w-4" />
                        {humanize(entry.kind)}
                      </span>
                    </td>
                    <td className="hidden px-2 py-2.5 sm:table-cell">
                      <ShortId value={entry.postingId} />
                    </td>
                    <td className={cx("whitespace-nowrap px-2 py-2.5 text-right font-semibold", entry.amount > 0 ? "text-ink-in" : "text-porcelain")}>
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

/** Loading (skeleton rows), error, empty, the items, then "Load more" while there may be more. */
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
      {history.loading && (
        <div className="grid gap-3">
          <span className="sr-only">Loading {what}…</span>
          {[0, 1, 2].map((row) => (
            <span key={row} aria-hidden className="h-9 animate-pulse rounded-md bg-panel-raised" />
          ))}
        </div>
      )}
      {history.error && <ErrorNotice error={history.error} />}
      {items && items.length === 0 && <p className="py-2 text-sm text-porcelain-3">{empty}</p>}
      {items && items.length > 0 && children(items)}
      {history.loadMoreError && (
        <div className="mt-3">
          <ErrorNotice error={history.loadMoreError} />
        </div>
      )}
      {items && history.hasMore && (
        <div className="mt-4 border-t border-rule pt-4">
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
