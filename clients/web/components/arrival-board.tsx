"use client";

import type { ReactNode } from "react";
import { outcomeWord, type Saga } from "@/lib/saga";
import { AlertIcon } from "./icons";
import { SagaLine } from "./saga-line";
import { Badge, LineChip, Money, cx } from "./ui";

/**
 * The status panel of one operation, from the moment it is sent to its terminus. At the terminus one outcome owns
 * the panel: the headline, the amount at display size, the whole line and, on a failure, the reason code as a
 * service alert. One live region (status, or alert for a refusal the user must notice), nothing nested in it that
 * announces on its own.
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
  /** The backend's reason code (amount-over-limit, bank-declined, …), shown as a service alert. */
  reason?: string | null;
  meta?: ReactNode;
  role?: "status" | "alert";
  className?: string;
}) {
  const failed = saga.outcome === "failed";
  const arrived = saga.outcome === "arrived";
  return (
    <div
      role={role}
      className={cx(
        "board-in rounded-xl border bg-midnight px-5 py-5 sm:px-7 sm:py-6",
        failed ? "border-alert/70" : arrived ? "border-porcelain/50" : "border-rule-strong",
        className,
      )}
    >
      <div className="flex flex-wrap items-start justify-between gap-x-6 gap-y-2">
        <p className={cx("font-extrabold leading-none tracking-tight", arrived || failed ? "text-[2rem] sm:text-[2.5rem]" : "text-[1.5rem]", failed && "text-alert-text")}>
          {headline}
        </p>
        <Badge tone={failed ? "bad" : arrived ? "ok" : "warn"}>{outcomeWord(saga.outcome)}</Badge>
      </div>
      {amount !== undefined && (
        <p className={cx("mt-3 font-bold leading-none tracking-tight", arrived || failed ? "text-[2.75rem] sm:text-[3.25rem]" : "text-[2rem]")}>
          <Money minor={amount} />
        </p>
      )}
      <SagaLine saga={saga} className="mt-6" />
      {detail && <div className="mt-4 max-w-[68ch] text-[0.95rem] leading-relaxed text-porcelain-2">{detail}</div>}
      {reason && (
        <p className="mt-4 flex flex-wrap items-center gap-x-2 gap-y-1 rounded-md border border-alert/70 bg-alert-ground px-3 py-2 text-sm">
          <AlertIcon className="size-4 shrink-0 text-alert-text" />
          <span className="whitespace-nowrap font-semibold text-alert-text">Service alert</span>
          <code className="whitespace-nowrap font-mono text-porcelain">{reason}</code>
        </p>
      )}
      {meta && (
        <p className="mt-5 flex flex-wrap items-center gap-x-3 gap-y-1 border-t border-rule pt-4 text-[0.8125rem] text-porcelain-3">
          <LineChip line={saga.line} />
          {meta}
        </p>
      )}
    </div>
  );
}
