import { describe, expect, it } from "vitest";
import { describeSaga, kycSaga, outcomeWord, topUpSaga, transferSaga, withdrawalSaga } from "./saga";

describe("saga lines", () => {
  it("maps KYC statuses to stations", () => {
    expect(kycSaga(null)).toMatchObject({ at: 0, outcome: "running" });
    expect(kycSaga("Pending")).toMatchObject({ at: 1, outcome: "running" });
    expect(kycSaga("Verified")).toMatchObject({ at: 2, outcome: "arrived" });
    expect(kycSaga("Rejected")).toMatchObject({ at: 1, outcome: "failed", failure: "Rejected" });
    expect(kycSaga("Rejected").released).toBeUndefined();
  });

  it("maps top-ups, transfers and withdrawals; a failure with a hold releases it", () => {
    expect(topUpSaga("requested")).toMatchObject({ at: 0, line: "in" });
    expect(topUpSaga("Declined")).toMatchObject({ outcome: "failed", failure: "Declined" });
    expect(transferSaga("Screening")).toMatchObject({ at: 2, outcome: "running", line: "out" });
    expect(transferSaga("Settling")).toMatchObject({ at: 3, outcome: "running", line: "out" });
    expect(transferSaga("Completed", false)).toMatchObject({ at: 3, outcome: "arrived", line: "in" });
    expect(transferSaga("Rejected")).toMatchObject({ failure: "Rejected", released: true });
    expect(withdrawalSaga("PayoutPending")).toMatchObject({ at: 2, line: "bank" });
    expect(withdrawalSaga("Failed")).toMatchObject({ failure: "Failed", released: true });
  });

  it("describes the train's position in words", () => {
    expect(describeSaga(transferSaga("Screening"))).toBe("Transfer sent: at Screening, next Posted.");
    expect(describeSaga(withdrawalSaga("Failed"))).toBe("Withdrawal: Requested, Held, Paying out, then Failed; hold released.");
    expect(outcomeWord("failed")).toBe("Suspended");
  });
});
