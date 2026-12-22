import type { KycStatus } from "./api/kyc";
import type { TopUpStatus, TransferStatus, WithdrawalStatus } from "./api/wallet";
import type { Line } from "./devbus";

/**
 * Every operation is a line with stations named after real backend states (the saga line, components/saga-line.tsx).
 * The model is built only from what the client already reads: statuses, and the phase of a request it sent itself.
 * Nothing is inferred beyond that: a transfer in `Screening` has its amount held (Wallet holds before it asks
 * Screening), so Requested and Held are passed; a rejected transfer or a failed withdrawal has its hold released
 * (the saga's compensation), drawn as the scarlet branch to "Released".
 */

export type SagaOutcome = "running" | "arrived" | "failed";

export interface Saga {
  /** What the line carries, e.g. "Transfer"; used for accessible names. */
  name: string;
  line: Line;
  /** The main line, first to terminus. */
  stations: string[];
  /** Index of the station the train is at (running), stopped at (failed: the branch leaves here), or the terminus. */
  at: number;
  outcome: SagaOutcome;
  /** On failure: the station the branch ends at (Rejected, Declined, Failed). */
  failure?: string;
  /** On failure: whether the compensation releases a hold ("Released"). */
  released?: boolean;
}

/** null: registered, KYC's read side has not caught up yet. */
export function kycSaga(status: KycStatus | null): Saga {
  const base = { name: "Identity", line: "identity" as const, stations: ["Registered", "Screening", "Verified"] };
  switch (status) {
    case null:
      return { ...base, at: 0, outcome: "running" };
    case "Pending":
      return { ...base, at: 1, outcome: "running" };
    case "Verified":
      return { ...base, at: 2, outcome: "arrived" };
    case "Rejected":
      return { ...base, at: 1, outcome: "failed", failure: "Rejected" };
  }
}

/** "requested": the POST is on its way; then the top-up's own status. */
export function topUpSaga(phase: "requested" | TopUpStatus): Saga {
  const base = { name: "Top up", line: "in" as const, stations: ["Requested", "Charging", "Credited"] };
  switch (phase) {
    case "requested":
      return { ...base, at: 0, outcome: "running" };
    case "Pending":
      return { ...base, at: 1, outcome: "running" };
    case "Completed":
      return { ...base, at: 2, outcome: "arrived" };
    case "Declined":
      return { ...base, at: 1, outcome: "failed", failure: "Declined" };
  }
}

/** A transfer as the given wallet sees it: sent (amber) or received (green). */
export function transferSaga(status: TransferStatus, sent = true): Saga {
  const base = {
    name: sent ? "Transfer sent" : "Transfer received",
    line: sent ? ("out" as const) : ("in" as const),
    stations: ["Requested", "Held", "Screening", "Posted"],
  };
  switch (status) {
    case "Screening":
      return { ...base, at: 2, outcome: "running" };
    case "Settling":
      return { ...base, at: 3, outcome: "running" };
    case "Completed":
      return { ...base, at: 3, outcome: "arrived" };
    case "Rejected":
      return { ...base, at: 2, outcome: "failed", failure: "Rejected", released: true };
  }
}

export function withdrawalSaga(status: WithdrawalStatus): Saga {
  const base = { name: "Withdrawal", line: "bank" as const, stations: ["Requested", "Held", "Paying out", "Paid"] };
  switch (status) {
    case "PayoutPending":
      return { ...base, at: 2, outcome: "running" };
    case "Completed":
      return { ...base, at: 3, outcome: "arrived" };
    case "Failed":
      return { ...base, at: 2, outcome: "failed", failure: "Failed", released: true };
  }
}

/** The departures-board word for an outcome. */
export function outcomeWord(outcome: SagaOutcome): string {
  return outcome === "arrived" ? "Arrived" : outcome === "failed" ? "Suspended" : "In transit";
}

/** One sentence for assistive tech: where the train is. */
export function describeSaga(saga: Saga): string {
  if (saga.outcome === "failed") {
    const passed = saga.stations.slice(0, saga.at + 1).join(", ");
    return `${saga.name}: ${passed}, then ${saga.failure}${saga.released ? "; hold released" : ""}.`;
  }
  const passed = saga.stations.slice(0, saga.at + 1).join(", ");
  if (saga.outcome === "arrived") return `${saga.name}: arrived at ${saga.stations[saga.at]} (${passed}).`;
  return `${saga.name}: at ${saga.stations[saga.at]}, next ${saga.stations.slice(saga.at + 1).join(", ")}.`;
}
