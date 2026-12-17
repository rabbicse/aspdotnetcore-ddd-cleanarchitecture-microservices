"use client";

import { api } from "@/lib/api";
import type { Customer } from "@/lib/api/kyc";
import type { Wallet } from "@/lib/api/wallet";
import { useIdentity } from "./identity";
import { usePoll } from "./use-poll";

/**
 * The customer's KYC record, polled while it is missing (the read side lags the write by a moment) or Pending
 * (Screening, or an operator, decides).
 *
 * Signed in through Chabi, it is the user's own record (GET /api/customers/me); with AUTH_MODE=none there is no user
 * (auth off, /me is always 404), so it is read by the demo customer's id.
 */
export function useCustomer(customerId: string | null) {
  const { mode } = useIdentity();
  return usePoll<Customer | null>(
    customerId && `customer:${mode}:${customerId}`,
    () => (mode === "chabi" ? api.kyc.getMyCustomer() : api.kyc.getCustomer(customerId!)),
    { intervalMs: 2500, until: (customer) => customer !== null && customer.status !== "Pending" },
  );
}

/**
 * The customer's wallet, polled until it exists: Wallet opens it after it hears KYC verified the customer.
 *
 * Signed in through Chabi, it is the user's own wallet (GET /api/wallets/me, found by the token's `sub`). With
 * AUTH_MODE=none there is no user (the APIs run with auth off and /me is always 404), so the demo looks the wallet up
 * by the customer picked in the header (GET /api/wallets?customerId=).
 */
export function useWallet(customerId: string | null, enabled: boolean) {
  const { mode } = useIdentity();
  return usePoll<Wallet | null>(
    customerId && enabled ? `wallet:${mode}:${customerId}` : null,
    () => (mode === "chabi" ? api.wallet.getMyWallet() : api.wallet.findWalletByCustomer(customerId!)),
    { intervalMs: 2500, until: (wallet) => wallet !== null },
  );
}
