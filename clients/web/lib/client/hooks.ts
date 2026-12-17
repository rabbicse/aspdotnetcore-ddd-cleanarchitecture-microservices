"use client";

import { api } from "@/lib/api";
import type { Customer } from "@/lib/api/kyc";
import type { Wallet } from "@/lib/api/wallet";
import { usePoll } from "./use-poll";

/**
 * The customer's KYC record, polled while it is missing (the read side lags the write by a moment) or Pending
 * (Screening, or an operator, decides).
 */
export function useCustomer(customerId: string | null) {
  return usePoll<Customer | null>(customerId && `customer:${customerId}`, () => api.kyc.getCustomer(customerId!), {
    intervalMs: 2500,
    until: (customer) => customer !== null && customer.status !== "Pending",
  });
}

/** The customer's wallet, polled until it exists: Wallet opens it after it hears KYC verified the customer. */
export function useWallet(customerId: string | null, enabled: boolean) {
  return usePoll<Wallet | null>(
    customerId && enabled ? `wallet:${customerId}` : null,
    () => api.wallet.findWalletByCustomer(customerId!),
    { intervalMs: 2500, until: (wallet) => wallet !== null },
  );
}
