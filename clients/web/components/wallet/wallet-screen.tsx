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
import { Card, ErrorNotice, Money, Notice, PageHeader, Spinner, cx, formatTime } from "../ui";
import { TopUpForm, TransferForm, WithdrawForm } from "./money-forms";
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

type Tab = "top-up" | "send" | "withdraw";

const tabs: { id: Tab; label: string }[] = [
  { id: "top-up", label: "Top up" },
  { id: "send", label: "Send" },
  { id: "withdraw", label: "Withdraw" },
];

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
  const [tab, setTab] = useState<Tab>("top-up");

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
    <div className="grid gap-6">
      <section aria-label="Balance" className="grid gap-4 sm:grid-cols-3">
        <div className="rounded-2xl bg-accent p-5 text-accent-text sm:col-span-2 sm:p-6">
          <p className="text-sm opacity-80">Available balance</p>
          <p className="mt-1 text-4xl font-semibold tracking-tight">
            <Money minor={current.availableBalance} />
          </p>
          <p className="mt-3 text-xs opacity-80">
            Wallet <span title={walletId} className="font-mono">{walletId.slice(0, 8)}…</span> · opened {formatTime(current.openedOn)}
          </p>
        </div>
        <div className="flex flex-col justify-center gap-3 rounded-2xl border border-border bg-surface p-5">
          <div>
            <p className="text-xs text-muted">Balance</p>
            <p className="text-lg font-semibold"><Money minor={current.balance} /></p>
          </div>
          <div>
            <p className="text-xs text-muted">On hold</p>
            <p className="text-lg font-semibold"><Money minor={held} /></p>
            <p className="text-xs text-muted">Transfers and withdrawals in flight</p>
          </div>
        </div>
      </section>

      {wallet.error && <ErrorNotice error={wallet.error} />}

      <Card>
        <div role="tablist" aria-label="Move money" className="mb-5 flex gap-1 rounded-lg bg-surface-muted p-1">
          {tabs.map((item) => (
            <button
              key={item.id}
              id={`tab-${item.id}`}
              role="tab"
              type="button"
              aria-selected={tab === item.id}
              aria-controls={`panel-${item.id}`}
              onClick={() => setTab(item.id)}
              className={cx(
                "flex-1 rounded-md px-3 py-2 text-sm font-medium transition-colors",
                tab === item.id ? "bg-surface text-text shadow-sm" : "text-muted hover:text-text",
              )}
            >
              {item.label}
            </button>
          ))}
        </div>
        <div role="tabpanel" id={`panel-${tab}`} aria-labelledby={`tab-${tab}`}>
          {tab === "top-up" && <TopUpForm walletId={walletId} keys={keys} onDone={refresh} />}
          {tab === "send" && <TransferForm wallet={current} keys={keys} onStarted={refresh} />}
          {tab === "withdraw" && <WithdrawForm wallet={current} keys={keys} onStarted={refresh} />}
        </div>
      </Card>

      <div className="grid gap-6 lg:grid-cols-2">
        <TransfersCard walletId={walletId} history={transfers} />
        <WithdrawalsCard history={withdrawals} />
      </div>

      <LedgerCard history={ledger} />
    </div>
  );
}
