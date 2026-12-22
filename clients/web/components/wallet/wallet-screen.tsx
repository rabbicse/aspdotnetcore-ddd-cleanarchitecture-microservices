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
  // The operation the Move money board shows: the live line leaves it out.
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
    <div className="grid items-start gap-5 @[60rem]:grid-cols-[minmax(0,1.85fr)_minmax(21rem,1fr)] @[96rem]:grid-cols-[minmax(0,1fr)_minmax(0,1fr)_minmax(26rem,0.9fr)] [&>*]:min-w-0">
      <section aria-label="Balance" data-card className="balance-card card-shadow rounded-card p-6 sm:px-8 sm:py-7 @[96rem]:col-span-2">
        <p className="font-semibold">Available balance</p>
        <p className="mt-1 text-[2.75rem] font-extrabold leading-none tracking-[-0.035em] sm:text-[4rem]">
          <Money minor={current.availableBalance} />
        </p>
        <dl className="mt-6 flex flex-wrap gap-x-10 gap-y-4">
          <div>
            <dt className="text-[0.875rem]">Balance</dt>
            <dd className="text-xl font-bold">
              <Money minor={current.balance} />
            </dd>
          </div>
          <div>
            <dt className="text-[0.875rem]">On hold</dt>
            <dd className="text-xl font-bold">
              <Money minor={held} />
            </dd>
          </div>
        </dl>
        <p className="mt-5 flex flex-wrap items-baseline gap-x-2 text-[0.875rem]">
          <span>Wallet</span>
          <ShortId value={walletId} className="text-[0.8125rem] text-inherit" />
          <span aria-hidden="true">·</span>
          <span>opened {formatTime(current.openedOn)}</span>
        </p>
      </section>

      {/* On a wide screen the forms stay in view, beside everything they change. */}
      <div className="@[60rem]:sticky @[60rem]:top-5 @[60rem]:col-start-2 @[60rem]:row-span-5 @[60rem]:row-start-1 @[96rem]:col-start-3 @[96rem]:row-span-4">
        <MoveMoney
          topUp={<TopUpForm walletId={walletId} keys={keys} onDone={refresh} onTrack={setTopUp} onBoard={setBoard} />}
          send={<TransferForm wallet={current} keys={keys} onStarted={refresh} follow={transfers.items} onBoard={setBoard} />}
          withdraw={<WithdrawForm wallet={current} keys={keys} onStarted={refresh} follow={withdrawals.items} onBoard={setBoard} />}
        />
      </div>

      <div className="grid gap-5 @[96rem]:col-span-2">
        {wallet.error && <ErrorNotice error={wallet.error} />}
        <LiveLine walletId={walletId} topUp={topUp} transfers={transfers.items} withdrawals={withdrawals.items} hide={board?.key} />
      </div>
      <TransfersCard walletId={walletId} history={transfers} />
      <WithdrawalsCard history={withdrawals} />
      <div className="@[96rem]:col-span-2">
        <LedgerCard history={ledger} />
      </div>
    </div>
  );
}
