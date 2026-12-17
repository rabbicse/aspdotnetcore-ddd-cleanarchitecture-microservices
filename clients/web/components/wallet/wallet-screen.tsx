"use client";

import Link from "next/link";
import { useCallback, useEffect, useState } from "react";
import { api } from "@/lib/api";
import type { Wallet } from "@/lib/api/wallet";
import { useCustomer, useWallet } from "@/lib/client/hooks";
import { readJson, writeJson } from "@/lib/client/storage";
import { useRealtime } from "@/lib/client/use-realtime";
import { usePoll } from "@/lib/client/use-poll";
import { IdempotencyKeys } from "@/lib/idempotency";
import { CustomerGate } from "../customer-gate";
import { Card, ErrorNotice, Money, Notice, PageHeader, ShortId, Spinner, cx, formatTime } from "../ui";
import { TopUpForm, TransferForm, WithdrawForm } from "./money-forms";
import { Operations, type Operation } from "./operations";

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
  // Live updates re-read balance and ledger on each push; polling stays as the (slower) fallback.
  const realtime = useRealtime({ walletId });
  const intervalMs = realtime.live ? 60_000 : 5000;
  const wallet = usePoll(`wallet-detail:${walletId}`, () => api.wallet.getWallet(walletId), { intervalMs });
  const ledger = usePoll(`ledger:${walletId}`, () => api.wallet.getLedger(walletId, 50), { intervalMs });
  const current = wallet.data ?? initial;

  // One key store for the page: a retry after an unknown outcome reuses its key (lib/idempotency.ts).
  const [keys] = useState(() => new IdempotencyKeys());
  const [tab, setTab] = useState<Tab>("top-up");
  const [operations, setOperations] = useState<Operation[]>(() => readJson(operationsKey(walletId), []));

  const refreshWallet = wallet.refresh;
  const refreshLedger = ledger.refresh;
  const refresh = useCallback(() => {
    refreshWallet();
    refreshLedger();
  }, [refreshWallet, refreshLedger]);
  useEffect(() => {
    if (realtime.pushes > 0) refresh();
  }, [realtime.pushes, refresh]);

  const track = (operation: Operation) => {
    setOperations((previous) => {
      const next = [operation, ...previous.filter((item) => item.id !== operation.id)].slice(0, 20);
      writeJson(operationsKey(walletId), next);
      return next;
    });
    refresh();
  };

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
          {tab === "send" && <TransferForm wallet={current} keys={keys} onStarted={track} />}
          {tab === "withdraw" && <WithdrawForm wallet={current} keys={keys} onStarted={track} />}
        </div>
      </Card>

      {operations.length > 0 && <Operations operations={operations} onSettled={refresh} />}

      <Card title="Ledger" actions={<span className="text-xs text-muted">Last 50 entries</span>}>
        {ledger.loading && <Spinner label="Loading…" />}
        {ledger.error && <ErrorNotice error={ledger.error} />}
        {ledger.data && ledger.data.length === 0 && <p className="text-sm text-muted">No entries yet. Top up to get started.</p>}
        {ledger.data && ledger.data.length > 0 && (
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
                {ledger.data.map((entry) => (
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
      </Card>
    </div>
  );
}

const operationsKey = (walletId: string) => `wallet-web:operations:${walletId}`;

/** "TransferIn" / "transfer-in" → "Transfer in". */
function humanize(kind: string): string {
  const words = kind.replace(/[-_]/g, " ").replace(/([a-z])([A-Z])/g, "$1 $2").toLowerCase();
  return words.charAt(0).toUpperCase() + words.slice(1);
}
