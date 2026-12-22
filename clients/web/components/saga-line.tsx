"use client";

import type { CSSProperties } from "react";
import { describeSaga, type Saga } from "@/lib/saga";
import { cx, lineInk } from "./ui";

/**
 * The signature of the app: an operation drawn as a line whose steps are the saga's real states (lib/saga.ts), in its
 * money's colour. A finished step is filled and ticked; the current one is a ring that waits with a slow pulse. When
 * the state moves on, the dot travels to the next step (220 ms, exponential ease-out) and the step fills. A failure
 * leaves the line at 45 degrees in the alert colour to its end (Rejected, Declined, Failed) and, where a hold is
 * released, runs on in dashes to "Released". With reduced motion nothing travels or pulses (globals.css).
 *
 * The drawing is one image for assistive tech, named by a sentence that says which step it is at.
 */
export function SagaLine({ saga, size = "full", className }: { saga: Saga; size?: "full" | "compact"; className?: string }) {
  return size === "compact" ? <CompactLine saga={saga} className={className} /> : <FullLine saga={saga} className={className} />;
}

const PAD = 7; // % kept free at each end, so the first and last labels fit
const ROW1 = 38; // px: the main line
const ROW2 = 84; // px: the failure branch
const BRANCH = ROW2 - ROW1; // px: the 45 degree leg of the branch, as wide as it is deep

function FullLine({ saga, className }: { saga: Saga; className?: string }) {
  const n = saga.stations.length;
  const failed = saga.outcome === "failed";
  const columns = n + (failed && saga.released ? 1 : 0);
  const x = (column: number) => PAD + (column * (100 - 2 * PAD)) / Math.max(1, columns - 1);
  const ink = lineInk[saga.line];
  const reached = saga.outcome === "arrived" ? n - 1 : saga.at;

  // The dot rides a full-width carriage moved with a transform (percentages of the line, not of the dot).
  const train: CSSProperties = { transform: failed ? `translate(${x(n - 1)}%, ${ROW2}px)` : `translate(${x(reached)}%, ${ROW1}px)` };

  return (
    <div role="img" aria-label={describeSaga(saga)} className={cx("saga-full relative w-full select-none", className)} style={{ height: failed ? 122 : 54 }}>
      {/* The part still ahead, then the part already done. */}
      <span aria-hidden className="absolute h-1 rounded-full bg-track" style={{ left: `${x(0)}%`, width: `${x(n - 1) - x(0)}%`, top: ROW1 - 2 }} />
      <span
        aria-hidden
        className="track-fill absolute h-1 rounded-full"
        style={{ left: `${x(0)}%`, width: `${x(n - 1) - x(0)}%`, top: ROW1 - 2, background: ink, transform: `scaleX(${reached / Math.max(1, n - 1)})` }}
      />

      {failed && (
        <>
          {/* 45 degrees down from the station where the saga stopped, then along to the failure terminus. */}
          <span
            aria-hidden
            className="absolute h-[3px] origin-left rotate-45 bg-alert"
            style={{ left: `${x(saga.at)}%`, top: ROW1 - 1.5, width: BRANCH * Math.SQRT2 }}
          />
          <span
            aria-hidden
            className="absolute h-[3px] bg-alert"
            style={{ left: `calc(${x(saga.at)}% + ${BRANCH - 1}px)`, width: `max(0px, calc(${x(n - 1) - x(saga.at)}% - ${BRANCH - 1}px))`, top: ROW2 - 1.5 }}
          />
          {saga.released && (
            <span
              aria-hidden
              className="absolute border-t-[3px] border-dashed border-alert"
              style={{ left: `${x(n - 1)}%`, width: `${x(n) - x(n - 1)}%`, top: ROW2 - 1.5 }}
            />
          )}
        </>
      )}

      {saga.stations.map((name, index) => {
        const state =
          saga.outcome === "arrived"
            ? index === n - 1
              ? "end"
              : "passed"
            : index < saga.at || (failed && index === saga.at)
              ? "passed"
              : index === saga.at
                ? "current"
                : "upcoming";
        return (
          <Station key={name} name={name} left={x(index)} top={ROW1} state={state} ink={ink} labelAbove />
        );
      })}

      {failed && (
        <>
          <Station name={saga.failure ?? "Stopped"} left={x(n - 1)} top={ROW2} state="failed" ink={ink} />
          {saga.released && <Station name="Released" left={x(n)} top={ROW2} state="released" ink={ink} />}
        </>
      )}

      {/* The dot that travels. Clipped (with a margin for the dot), so the carriage never widens the page. */}
      <span aria-hidden className="pointer-events-none absolute inset-0 z-20" style={{ overflow: "clip", overflowClipMargin: "12px" }}>
        <span className="train absolute left-0 top-0 h-0 w-full" style={train}>
          <span
            className="absolute left-0 top-0 size-2 -translate-x-1/2 -translate-y-1/2 rounded-full"
            style={{ background: failed ? "var(--alert)" : ink, opacity: saga.outcome === "running" ? 1 : 0 }}
          />
        </span>
      </span>
    </div>
  );
}

type StationState = "passed" | "current" | "upcoming" | "end" | "failed" | "released";

function Station({
  name,
  left,
  top,
  state,
  ink,
  labelAbove = false,
}: {
  name: string;
  left: number;
  top: number;
  state: StationState;
  ink: string;
  labelAbove?: boolean;
}) {
  const big = state === "current" || state === "end" || state === "failed";
  const ring: CSSProperties =
    state === "passed" || state === "end"
      ? { background: ink, borderColor: ink }
      : state === "current"
        ? { background: "var(--card)", borderColor: ink }
        : state === "failed"
          ? { background: "var(--alert)", borderColor: "var(--alert)" }
          : state === "released"
            ? { background: "var(--card)", borderColor: "var(--alert)", borderStyle: "dashed" }
            : { background: "var(--card)", borderColor: "var(--track)" };

  return (
    <>
      {state === "current" && (
        <span aria-hidden className="station-pulse absolute z-0 size-6 -translate-x-1/2 -translate-y-1/2 rounded-full border-2" style={{ left: `${left}%`, top, borderColor: ink }} />
      )}
      <span
        aria-hidden
        className={cx("station-fill absolute z-10 -translate-x-1/2 -translate-y-1/2 rounded-full border-[3px]", big ? "size-6" : "size-[1.125rem]")}
        style={{ left: `${left}%`, top, ...ring }}
      />
      {(state === "passed" || state === "end" || state === "failed") && (
        <svg
          aria-hidden
          viewBox="0 0 8 8"
          className={cx("absolute z-30 -translate-x-1/2 -translate-y-1/2 text-card", big ? "size-3" : "size-2.5")}
          style={{ left: `${left}%`, top }}
          fill="none"
          stroke="currentColor"
          strokeWidth={1.6}
          strokeLinecap="round"
          strokeLinejoin="round"
        >
          <path d={state === "failed" ? "m1.5 1.5 5 5M6.5 1.5l-5 5" : "m1 4.5 2 2 4-4.5"} />
        </svg>
      )}
      <span
        aria-hidden
        className={cx(
          "saga-label absolute -translate-x-1/2 whitespace-nowrap text-[0.875rem] font-semibold leading-none",
          state === "current" || state === "end"
            ? "text-fg"
            : state === "failed" || state === "released"
              ? "text-alert-text"
              : state === "passed"
                ? "text-fg-2"
                : "text-fg-3",
        )}
        style={{ left: `${left}%`, top: labelAbove ? top - 33 : top + 20 }}
      >
        {name}
      </span>
    </>
  );
}

/** The list's form: the same line in miniature, without labels. */
function CompactLine({ saga, className }: { saga: Saga; className?: string }) {
  const failed = saga.outcome === "failed";
  const names = failed
    ? [...saga.stations.slice(0, saga.at + 1), saga.failure ?? "Stopped", ...(saga.released ? ["Released"] : [])]
    : saga.stations;
  const n = names.length;
  const x = (index: number) => 6 + (index * 88) / Math.max(1, n - 1);
  const ink = lineInk[saga.line];
  const reached = saga.outcome === "arrived" ? n - 1 : saga.at;
  const failAt = saga.at + 1;

  return (
    <div role="img" aria-label={describeSaga(saga)} className={cx("relative h-4 w-28 shrink-0", className)}>
      <span aria-hidden className="absolute top-[6.5px] h-[3px] rounded-full bg-track" style={{ left: `${x(0)}%`, width: `${x(n - 1) - x(0)}%` }} />
      <span
        aria-hidden
        className="track-fill absolute top-[6px] h-1 rounded-full"
        style={{ left: `${x(0)}%`, width: `${x(n - 1) - x(0)}%`, background: ink, transform: `scaleX(${(failed ? saga.at : reached) / Math.max(1, n - 1)})` }}
      />
      {failed && (
        <>
          <span aria-hidden className="absolute top-[6.5px] h-[3px] bg-alert" style={{ left: `${x(saga.at)}%`, width: `${x(failAt) - x(saga.at)}%` }} />
          {saga.released && (
            <span
              aria-hidden
              className="absolute top-[6.5px] border-t-[3px] border-dashed border-alert"
              style={{ left: `${x(failAt)}%`, width: `${x(failAt + 1) - x(failAt)}%` }}
            />
          )}
        </>
      )}
      {names.map((name, index) => {
        const isFailure = failed && index === failAt;
        const isReleased = failed && index === failAt + 1;
        const current = !failed && index === reached;
        const passed = failed ? index <= saga.at : index < reached;
        return (
          <span
            key={`${name}-${index}`}
            aria-hidden
            className={cx(
              "station-fill absolute top-2 -translate-x-1/2 -translate-y-1/2 rounded-full",
              current || isFailure ? "size-3 border-2" : "size-2.5 border-2",
              isReleased && "border-dashed",
            )}
            style={{
              left: `${x(index)}%`,
              background: passed || (current && saga.outcome === "arrived") ? ink : isFailure ? "var(--alert)" : "var(--card)",
              borderColor: isFailure || isReleased ? "var(--alert)" : passed || current ? ink : "var(--track)",
            }}
          />
        );
      })}
    </div>
  );
}
