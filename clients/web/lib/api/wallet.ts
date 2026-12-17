import type { HttpClient } from "./http";
import { orNullOn404 } from "./kyc";

/** Wallet API. Amounts are integers in minor units (poisha), currency BDT. */

export interface Wallet {
  walletId: string;
  customerId: string;
  balance: number;
  /** Balance minus open holds (transfers and withdrawals in flight). */
  availableBalance: number;
  currency: string;
  version: number;
  openedOn: string;
}

export interface LedgerEntry {
  entryId: string;
  postingId: string;
  kind: string;
  /** Signed: credits are positive, debits negative. */
  amount: number;
  createdOn: string;
}

export interface TopUpResult {
  topUpId: string;
  walletId: string;
  amount: number;
  currency: string;
  balance: number;
  availableBalance: number;
  /** True when the server answered with the stored result of an earlier request with the same key. */
  replayed: boolean;
}

export type TransferStatus = "Screening" | "Completed" | "Rejected";
export type WithdrawalStatus = "PayoutPending" | "Completed" | "Failed";

export interface Transfer {
  transferId: string;
  fromWalletId: string;
  toWalletId: string;
  amount: number;
  currency: string;
  status: TransferStatus;
  rejectionReason?: string | null;
  createdOn: string;
  updatedOn: string;
}

export interface Withdrawal {
  withdrawalId: string;
  walletId: string;
  amount: number;
  currency: string;
  status: WithdrawalStatus;
  failureReason?: string | null;
  createdOn: string;
  updatedOn: string;
}

export const isFinalTransfer = (status: TransferStatus) => status !== "Screening";
export const isFinalWithdrawal = (status: WithdrawalStatus) => status !== "PayoutPending";

const id = encodeURIComponent;
const idempotency = (key: string) => ({ "Idempotency-Key": key });

export function walletApi(http: HttpClient) {
  return {
    /**
     * The signed-in user's own wallet (the one whose owner is the token's `sub`), or null: it opens asynchronously
     * after KYC verifies the customer. With auth off there is no user, so Wallet always answers 404 here; use
     * {@link findWalletByCustomer} then.
     */
    getMyWallet(): Promise<Wallet | null> {
      return orNullOn404(http.request<Wallet>("wallet", "/api/wallets/me"));
    },

    /**
     * A customer's wallet, or null: it opens asynchronously after KYC verifies the customer. The owner and operators
     * get the whole wallet; anyone else only `{ walletId, customerId, currency }` (enough to address a transfer).
     */
    findWalletByCustomer(customerId: string): Promise<Wallet | null> {
      return orNullOn404(http.request<Wallet>("wallet", `/api/wallets?customerId=${id(customerId)}`));
    },

    async getWallet(walletId: string): Promise<Wallet> {
      return (await http.request<Wallet>("wallet", `/api/wallets/${id(walletId)}`)).data;
    },

    async getLedger(walletId: string, limit = 50): Promise<LedgerEntry[]> {
      return (await http.request<LedgerEntry[]>("wallet", `/api/wallets/${id(walletId)}/ledger?limit=${limit}`)).data;
    },

    async topUp(walletId: string, amount: number, key: string): Promise<TopUpResult> {
      const response = await http.request<Omit<TopUpResult, "replayed">>(
        "wallet",
        `/api/wallets/${id(walletId)}/top-ups`,
        { method: "POST", body: { amount }, headers: idempotency(key) },
      );
      return { ...response.data, replayed: response.headers.get("Idempotency-Replayed") === "true" };
    },

    async createTransfer(
      transfer: { fromWalletId: string; toWalletId: string; amount: number },
      key: string,
    ): Promise<{ transferId: string; status: TransferStatus }> {
      return (
        await http.request<{ transferId: string; status: TransferStatus }>("wallet", "/api/transfers", {
          method: "POST",
          body: transfer,
          headers: idempotency(key),
        })
      ).data;
    },

    async getTransfer(transferId: string): Promise<Transfer> {
      return (await http.request<Transfer>("wallet", `/api/transfers/${id(transferId)}`)).data;
    },

    async createWithdrawal(
      withdrawal: { walletId: string; amount: number; bankAccountRef: string },
      key: string,
    ): Promise<{ withdrawalId: string; status: WithdrawalStatus }> {
      return (
        await http.request<{ withdrawalId: string; status: WithdrawalStatus }>("wallet", "/api/withdrawals", {
          method: "POST",
          body: withdrawal,
          headers: idempotency(key),
        })
      ).data;
    },

    async getWithdrawal(withdrawalId: string): Promise<Withdrawal> {
      return (await http.request<Withdrawal>("wallet", `/api/withdrawals/${id(withdrawalId)}`)).data;
    },
  };
}

export type WalletApi = ReturnType<typeof walletApi>;
