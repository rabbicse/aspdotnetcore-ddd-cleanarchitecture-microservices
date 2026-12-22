"use client";

import type { ReactNode } from "react";
import { outcomeWord, type Saga } from "@/lib/saga";
import { AlertIcon } from "./icons";
import { SagaLine } from "./saga-line";
import { Badge, LineChip, Money, cx, tintOf } from "./ui";

/**
 * The status of one operation, from the moment it is sent to its end. The headline and the amount own an area in the
 * money's colour, or in the alert colour when the operation was stopped; the saga line, the explanation and the
 * reason code follow on the card that hosts it. One live region (status, or alert for a refusal the user must
 * notice), nothing nested in it that announces on its own.
 */
export function ArrivalBoard({
  saga,
  headline,
  amount,
  detail,
  reason,
  meta,
  role = "status",
  className,
}: {
  saga: Saga;
  headline: string;
  amount?: number;
  detail?: ReactNode;
  /** The backend's reason code (amount-over-limit, bank-declined, …), shown under the board. */
  reason?: string | null;
  meta?: ReactNode;
  role?: "status" | "alert";
  className?: string;
}) {
  const failed = saga.outcome === "failed";
  const arrived = saga.outcome === "arrived";
  return (
    <div role={role} className={cx("board-in", className)}>
      <div data-money={failed ? "alert" : tintOf(saga.line)} className="m-tile rounded-2xl p-5">
        <div className="flex flex-wrap items-center justify-between gap-x-4 gap-y-2">
          <p className={cx("font-extrabold leading-tight tracking-tight", arrived || failed ? "text-[1.625rem]" : "text-[1.25rem]")}>{headline}</p>
          <Badge plain tone={failed ? "bad" : arrived ? "ok" : "warn"}>
            {outcomeWord(saga.outcome)}
          </Badge>
        </div>
        {amount !== undefined && (
          <p className={cx("mt-2 font-extrabold leading-none tracking-[-0.03em]", arrived || failed ? "text-[2.5rem]" : "text-[2rem]")}>
            <Money minor={amount} />
          </p>
        )}
      </div>
      <SagaLine saga={saga} className="mt-5" />
      {detail && <div className="mt-4 max-w-[68ch] leading-relaxed text-fg-2">{detail}</div>}
      {reason && (
        <p className="mt-4 flex flex-wrap items-center gap-x-2 gap-y-1 rounded-ctl bg-alert-ground px-3.5 py-2.5 text-[0.9375rem] text-alert-text">
          <AlertIcon className="size-4 shrink-0" />
          <span className="font-semibold">Reason</span>
          <code className="font-mono">{reason}</code>
        </p>
      )}
      {meta && (
        <p className="mt-5 flex flex-wrap items-center gap-x-2.5 gap-y-1 border-t border-rule pt-4 text-[0.875rem] text-fg-3">
          <LineChip line={saga.line} />
          {meta}
        </p>
      )}
    </div>
  );
}
