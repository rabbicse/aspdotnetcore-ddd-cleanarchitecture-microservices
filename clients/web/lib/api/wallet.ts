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

export type TopUpStatus = "Pending" | "Completed" | "Declined";

/** The answer to a top-up request (202): the top-up is stored Pending; the card gateway answers over Kafka. */
export interface TopUpAccepted {
  topUpId: string;
  status: TopUpStatus;
  /** True when the server answered with the stored result of an earlier request with the same key. */
  replayed: boolean;
}

/** A top-up: GET /api/top-ups/{topUpId}. The wallet's balance changes only once it is Completed. */
export interface TopUp {
  topUpId: string;
  walletId: string;
  amount: number;
  currency: string;
  status: TopUpStatus;
  /** The card gateway's reason code when Declined. */
  declineReason?: string | null;
  createdOn: string;
  updatedOn: string;
}

/** `Settling`: cleared and debited, the credit to the recipient on its way (two legs through the clearing account). */
export type TransferStatus = "Screening" | "Settling" | "Completed" | "Rejected";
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

export const isFinalTopUp = (status: TopUpStatus) => status !== "Pending";
export const isFinalTransfer = (status: TransferStatus) => status === "Completed" || status === "Rejected";
export const isFinalWithdrawal = (status: WithdrawalStatus) => status !== "PayoutPending";

/** One page of a history list: `limit` 1..500 (default 50), `offset` >= 0 (default 0). */
export interface Page {
  limit?: number;
  offset?: number;
}

/** Whether the wallet sent the transfer (otherwise it received it). */
export const isSentBy = (transfer: Pick<Transfer, "fromWalletId">, walletId: string) => transfer.fromWalletId === walletId;

const id = encodeURIComponent;
const page = (limit: number, offset: number) => `limit=${limit}&offset=${offset}`;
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

    /** The wallet's newest ledger entries (`limit` 1..500). The ledger has no `offset`: ask for more by raising `limit`. */
    async getLedger(walletId: string, limit = 50): Promise<LedgerEntry[]> {
      return (await http.request<LedgerEntry[]>("wallet", `/api/wallets/${id(walletId)}/ledger?limit=${limit}`)).data;
    },

    /**
     * The wallet's transfers, sent and received, in every state, newest first (`limit` 1..500, `offset` how many of
     * the newest to skip). The wallet sent a transfer when `fromWalletId` is its id ({@link isSentBy}).
     */
    async listTransfers(walletId: string, { limit = 50, offset = 0 }: Page = {}): Promise<Transfer[]> {
      return (await http.request<Transfer[]>("wallet", `/api/wallets/${id(walletId)}/transfers?${page(limit, offset)}`)).data;
    },

    /** The wallet's withdrawals in every state, newest first; paged like {@link listTransfers}. */
    async listWithdrawals(walletId: string, { limit = 50, offset = 0 }: Page = {}): Promise<Withdrawal[]> {
      return (await http.request<Withdrawal[]>("wallet", `/api/wallets/${id(walletId)}/withdrawals?${page(limit, offset)}`)).data;
    },

    /**
     * Requests a top-up (202): the card is charged asynchronously (Wallet -> Kafka -> Partners -> Kafka -> Wallet).
     * Follow it with {@link getTopUp} or {@link waitForTopUp}.
     */
    async topUp(walletId: string, amount: number, key: string): Promise<TopUpAccepted> {
      const response = await http.request<Omit<TopUpAccepted, "replayed">>(
        "wallet",
        `/api/wallets/${id(walletId)}/top-ups`,
        { method: "POST", body: { amount }, headers: idempotency(key) },
      );
      return { topUpId: response.data.topUpId, status: response.data.status, replayed: response.headers.get("Idempotency-Replayed") === "true" };
    },

    async getTopUp(topUpId: string): Promise<TopUp> {
      return (await http.request<TopUp>("wallet", `/api/top-ups/${id(topUpId)}`)).data;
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

export interface WaitOptions {
  /** How long to keep asking before giving up (the top-up is then still Pending). Default 30 s. */
  timeoutMs?: number;
  /** The pause between two reads. Default 1 s. */
  intervalMs?: number;
  /** For tests. */
  sleep?: (ms: number) => Promise<void>;
  now?: () => number;
}

/**
 * Polls a top-up until the card gateway's answer has been applied (Completed or Declined), or the timeout passes;
 * returns the last state read, which is still Pending after a timeout (the top-up goes on server-side).
 */
export async function waitForTopUp(
  api: Pick<WalletApi, "getTopUp">,
  topUpId: string,
  { timeoutMs = 30_000, intervalMs = 1_000, sleep = (ms) => new Promise((r) => setTimeout(r, ms)), now = Date.now }: WaitOptions = {},
): Promise<TopUp> {
  const deadline = now() + timeoutMs;
  for (;;) {
    const topUp = await api.getTopUp(topUpId);
    if (isFinalTopUp(topUp.status) || now() + intervalMs > deadline) return topUp;
    await sleep(intervalMs);
  }
}
