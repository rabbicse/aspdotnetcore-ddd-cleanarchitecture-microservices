"use client";

import type { CSSProperties } from "react";
import { describeSaga, type Saga } from "@/lib/saga";
import { cx, lineInk } from "./ui";

/**
 * The signature of the app: an operation drawn as a metro line whose stations are the saga's real states
 * (lib/saga.ts). The current station is a porcelain ring that waits with a slow pulse; when the state moves on, the
 * train travels the segment to the next station (220 ms, exponential ease-out) and the station fills. A failure
 * leaves the line at 45 degrees in scarlet to its terminus (Rejected, Declined, Failed) and, where a hold is
 * released, runs on in scarlet dashes to "Released". With reduced motion nothing travels or pulses (globals.css).
 *
 * The drawing is one image for assistive tech, named by a sentence that says where the train is.
 */
export function SagaLine({ saga, size = "full", className }: { saga: Saga; size?: "full" | "compact"; className?: string }) {
  return size === "compact" ? <CompactLine saga={saga} className={className} /> : <FullLine saga={saga} className={className} />;
}

const PAD = 7; // % kept free at each end, so the first and last labels fit
const ROW1 = 30; // px: the main line
const ROW2 = 74; // px: the failure branch
const BRANCH = ROW2 - ROW1; // px: the 45 degree leg of the branch, as wide as it is deep

function FullLine({ saga, className }: { saga: Saga; className?: string }) {
  const n = saga.stations.length;
  const failed = saga.outcome === "failed";
  const columns = n + (failed && saga.released ? 1 : 0);
  const x = (column: number) => PAD + (column * (100 - 2 * PAD)) / Math.max(1, columns - 1);
  const ink = lineInk[saga.line];
  const reached = saga.outcome === "arrived" ? n - 1 : saga.at;

  // The train rides a full-width carriage moved with a transform (percentages of the line, not of the dot).
  const train: CSSProperties = { transform: failed ? `translate(${x(n - 1)}%, ${ROW2}px)` : `translate(${x(reached)}%, ${ROW1}px)` };

  return (
    <div role="img" aria-label={describeSaga(saga)} className={cx("saga-full relative w-full select-none", className)} style={{ height: failed ? 108 : 46 }}>
      {/* The track still ahead, then the part the train has run. */}
      <span aria-hidden className="absolute h-0.5 bg-porcelain-4" style={{ left: `${x(0)}%`, width: `${x(n - 1) - x(0)}%`, top: ROW1 - 1 }} />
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
              ? "terminus"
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

      {/* The train. */}
      {/* Clipped (with a margin for the dot), so the carriage never widens the page. */}
      <span aria-hidden className="pointer-events-none absolute inset-0 z-20" style={{ overflow: "clip", overflowClipMargin: "12px" }}>
        <span className="train absolute left-0 top-0 h-0 w-full" style={train}>
          <span
            className="absolute left-0 top-0 size-2.5 -translate-x-1/2 -translate-y-1/2 rounded-full ring-2 ring-midnight"
            style={{ background: failed ? "var(--alert)" : ink }}
          />
        </span>
      </span>
    </div>
  );
}

type StationState = "passed" | "current" | "upcoming" | "terminus" | "failed" | "released";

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
  const big = state === "current" || state === "terminus" || state === "failed";
  const ring: CSSProperties =
    state === "passed"
      ? { background: "var(--porcelain)", borderColor: "var(--midnight)" }
      : state === "current"
        ? { background: "var(--panel)", borderColor: "var(--porcelain)" }
        : state === "terminus"
          ? { background: ink === "var(--porcelain)" ? "var(--panel)" : ink, borderColor: "var(--porcelain)" }
          : state === "failed"
            ? { background: "var(--panel)", borderColor: "var(--alert)" }
            : state === "released"
              ? { background: "var(--panel)", borderColor: "var(--alert)", borderStyle: "dashed" }
              : { background: "var(--panel)", borderColor: "var(--porcelain-4)" };

  return (
    <>
      {state === "current" && (
        <span aria-hidden className="station-pulse absolute z-0 size-[22px] -translate-x-1/2 -translate-y-1/2 rounded-full border-2 border-porcelain" style={{ left: `${left}%`, top }} />
      )}
      <span
        aria-hidden
        className={cx(
          "station-fill absolute z-10 -translate-x-1/2 -translate-y-1/2 rounded-full",
          big ? "size-[22px] border-[3px]" : state === "released" ? "size-4 border-2" : "size-3.5 border-[3px]",
        )}
        style={{ left: `${left}%`, top, ...ring }}
      />
      {state === "failed" && (
        <svg
          aria-hidden
          viewBox="0 0 8 8"
          className="absolute z-30 size-2 -translate-x-1/2 -translate-y-1/2 text-alert-text"
          style={{ left: `${left}%`, top }}
          stroke="currentColor"
          strokeWidth={1.8}
          strokeLinecap="round"
        >
          <path d="m1 1 6 6M7 1 1 7" />
        </svg>
      )}
      <span
        aria-hidden
        className={cx(
          "signage saga-label absolute -translate-x-1/2 whitespace-nowrap text-[0.6875rem] font-bold leading-none",
          state === "current" || state === "terminus"
            ? "text-porcelain"
            : state === "failed" || state === "released"
              ? "text-alert-text"
              : state === "passed"
                ? "text-porcelain-2"
                : "text-porcelain-3",
        )}
        style={{ left: `${left}%`, top: labelAbove ? top - 27 : top + 17 }}
      >
        {name}
      </span>
    </>
  );
}

/** The departures board's form: the same line in miniature, without labels. */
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
      <span aria-hidden className="absolute top-[7px] h-0.5 bg-porcelain-4" style={{ left: `${x(0)}%`, width: `${x(n - 1) - x(0)}%` }} />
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
              current || isFailure ? "size-3 border-2" : "size-2 border-2",
              isReleased && "border-dashed",
            )}
            style={{
              left: `${x(index)}%`,
              background: passed ? "var(--porcelain)" : current && saga.outcome === "arrived" && ink !== "var(--porcelain)" ? ink : "var(--panel)",
              borderColor: isFailure || isReleased ? "var(--alert)" : passed ? "var(--midnight)" : current ? "var(--porcelain)" : "var(--porcelain-4)",
            }}
          />
        );
      })}
    </div>
  );
}
