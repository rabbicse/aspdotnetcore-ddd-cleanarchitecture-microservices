"use client";

import Link from "next/link";
import { useCallback, useEffect, useState } from "react";
import { api } from "@/lib/api";
import { isFinalTransfer, isFinalWithdrawal, type LedgerEntry, type Transfer, type Wallet, type Withdrawal } from "@/lib/api/wallet";
import { useCustomer, useWallet } from "@/lib/client/hooks";
import { useHistory } from "@/lib/client/use-history";
import { useRealtime } from "@/lib/client/use-realtime";
import { usePoll } from "@/lib/client/use-poll";
import { IdempotencyKeys } from "@/lib/idempotency";
import { CustomerGate } from "../customer-gate";
import { Card, ErrorNotice, Money, Notice, PageHeader, ShortId, Spinner, formatTime } from "../ui";
import { LiveLine } from "./live-line";
import { MoveMoney } from "./move-money";
import { TopUpForm, TransferForm, WithdrawForm, type BoardState, type TopUpTrack } from "./money-forms";
import { LedgerCard, TransfersCard, WithdrawalsCard } from "./history";

export function WalletScreen() {
  return (
    <>
      <PageHeader
        title="Wallet"
        description="Your balance and ledger. Top up, send money to another customer, or withdraw to a bank account."
      />
      <CustomerGate>{(customerId) => <WalletLoader customerId={customerId} />}</CustomerGate>
    </>
  );
}

/** Waits for KYC to verify the customer, then for Wallet to open the wallet (both arrive asynchronously). */
function WalletLoader({ customerId }: { customerId: string }) {
  const customer = useCustomer(customerId);
  const verified = customer.data?.status === "Verified";
  const wallet = useWallet(customerId, verified);

  if (customer.loading) return <Spinner label="Checking your KYC status…" />;
  if (!verified) {
    return (
      <Card>
        <Notice tone={customer.data?.status === "Rejected" ? "bad" : "warn"} title="No wallet yet">
          A wallet opens once KYC has verified you. Current status: {customer.data?.status ?? "registering"}.{" "}
          <Link href="/onboarding" className="font-medium underline">
            See onboarding
          </Link>
        </Notice>
        {customer.error && <div className="mt-4"><ErrorNotice error={customer.error} /></div>}
      </Card>
    );
  }
  if (!wallet.data) {
    return (
      <Card>
        <Spinner label="Verified. Wallet is opening your wallet…" />
        {wallet.error && <div className="mt-4"><ErrorNotice error={wallet.error} /></div>}
      </Card>
    );
  }
  return <WalletDashboard initial={wallet.data} />;
}

function WalletDashboard({ initial }: { initial: Wallet }) {
  const walletId = initial.walletId;
  // Live updates re-read balance, history and ledger on each push; polling stays as the (slower) fallback.
  const realtime = useRealtime({ walletId });
  const intervalMs = realtime.live ? 60_000 : 5000;
  const wallet = usePoll(`wallet-detail:${walletId}`, () => api.wallet.getWallet(walletId), { intervalMs });
  const current = wallet.data ?? initial;

  const refreshWallet = wallet.refresh;
  const ledger = useHistory<LedgerEntry>(`ledger:${walletId}`, {
    fetch: (_offset, limit) => api.wallet.getLedger(walletId, limit),
    idOf: (entry) => entry.entryId,
    offsetPaging: false,
    intervalMs,
  });
  const refreshLedger = ledger.refresh;
  // When a transfer or withdrawal ends, the balance and the ledger change: reload them at once.
  const settled = useCallback(() => {
    refreshWallet();
    refreshLedger();
  }, [refreshWallet, refreshLedger]);
  const transfers = useHistory<Transfer>(`transfers:${walletId}`, {
    fetch: (offset, limit) => api.wallet.listTransfers(walletId, { offset, limit }),
    idOf: (transfer) => transfer.transferId,
    offsetPaging: true,
    intervalMs,
    pending: (transfer) => !isFinalTransfer(transfer.status),
    onSettled: settled,
  });
  const withdrawals = useHistory<Withdrawal>(`withdrawals:${walletId}`, {
    fetch: (offset, limit) => api.wallet.listWithdrawals(walletId, { offset, limit }),
    idOf: (withdrawal) => withdrawal.withdrawalId,
    offsetPaging: true,
    intervalMs,
    pending: (withdrawal) => !isFinalWithdrawal(withdrawal.status),
    onSettled: settled,
  });

  // One key store for the page: a retry after an unknown outcome reuses its key (lib/idempotency.ts).
  const [keys] = useState(() => new IdempotencyKeys());
  // The top-up this page sent last, for the live line (top-ups have no history list of their own).
  const [topUp, setTopUp] = useState<TopUpTrack | null>(null);
  // The operation the Move money board shows: the live line leaves it out, the panel turns scarlet on a refusal.
  const [board, setBoard] = useState<BoardState | null>(null);

  const refreshTransfers = transfers.refresh;
  const refreshWithdrawals = withdrawals.refresh;
  const refresh = useCallback(() => {
    refreshWallet();
    refreshLedger();
    refreshTransfers();
    refreshWithdrawals();
  }, [refreshWallet, refreshLedger, refreshTransfers, refreshWithdrawals]);
  useEffect(() => {
    if (realtime.pushes > 0) refresh();
  }, [realtime.pushes, refresh]);

  const held = current.balance - current.availableBalance;

  return (
    <div className="grid gap-6 [&>*]:min-w-0">
      <div className="grid gap-6 @[60rem]:grid-cols-[minmax(0,0.9fr)_minmax(0,1.1fr)] [&>*]:min-w-0">
        <section aria-label="Balance" data-card className="flex flex-col justify-between gap-6 rounded-xl border border-rule bg-panel p-6 sm:p-7">
          <div>
            <p className="text-[0.95rem] font-semibold text-porcelain-2">Available balance</p>
            <p className="mt-2 text-[3rem] font-extrabold leading-none tracking-tight sm:text-[3.75rem]">
              <Money minor={current.availableBalance} />
            </p>
          </div>
          <dl className="grid grid-cols-2">
            <div className="pr-5">
              <dt className="text-[0.8125rem] text-porcelain-3">Balance</dt>
              <dd className="mt-1 text-xl font-bold tabular-nums">
                <Money minor={current.balance} />
              </dd>
            </div>
            <div className="border-l border-rule pl-5">
              <dt className="text-[0.8125rem] text-porcelain-3">On hold</dt>
              <dd className="mt-1 text-xl font-bold tabular-nums">
                <Money minor={held} />
              </dd>
              <dd className="mt-0.5 text-[0.75rem] text-porcelain-3">Transfers and withdrawals in flight</dd>
            </div>
          </dl>
          <p className="flex flex-wrap items-baseline gap-x-2 text-[0.8125rem] text-porcelain-3">
            <span>Wallet</span>
            <ShortId value={walletId} className="text-[0.8125rem] text-porcelain-2" />
            <span aria-hidden="true">·</span>
            <span>opened {formatTime(current.openedOn)}</span>
          </p>
        </section>
        <LiveLine walletId={walletId} topUp={topUp} transfers={transfers.items} withdrawals={withdrawals.items} hide={board?.key} />
      </div>

      {wallet.error && <ErrorNotice error={wallet.error} />}

      <MoveMoney
        alert={board?.outcome === "failed"}
        topUp={<TopUpForm walletId={walletId} keys={keys} onDone={refresh} onTrack={setTopUp} onBoard={setBoard} />}
        send={<TransferForm wallet={current} keys={keys} onStarted={refresh} follow={transfers.items} onBoard={setBoard} />}
        withdraw={<WithdrawForm wallet={current} keys={keys} onStarted={refresh} follow={withdrawals.items} onBoard={setBoard} />}
      />

      <TransfersCard walletId={walletId} history={transfers} />
      <WithdrawalsCard history={withdrawals} />
      <LedgerCard history={ledger} />
    </div>
  );
}
