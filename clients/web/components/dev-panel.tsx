"use client";

import { useState, type KeyboardEvent } from "react";
import { useDevBus } from "@/lib/client/dev-panel-state";
import { devBus, type HttpEntry, type JournalEntry, type PushEntry, type SocketEntry } from "@/lib/devbus";
import { ClearIcon, CloseIcon, PauseIcon, PlayIcon } from "./icons";
import { LineChip, cx } from "./ui";

/**
 * The developer panel: a live journal of every call this page makes (through the gateway, to the sandbox, to this
 * app's own route handlers, to object storage) and every realtime push, newest first, tagged with its line's ink.
 * It shows only what the client already sends and receives (lib/devbus.ts): method, path, status, time, the
 * Idempotency-Key, the correlation id and traceparent when present; never bodies or tokens.
 *
 * Docked on the right on wide screens, a drawer over the page below that, a bottom sheet on phones.
 */
export function DevPanel({ onClose }: { onClose: () => void }) {
  const { entries, paused } = useDevBus();
  const [filter, setFilter] = useState<"all" | "http" | "push">("all");
  const shown = entries.filter((entry) => filter === "all" || (filter === "http" ? entry.kind === "http" : entry.kind !== "http"));

  function onKeyDown(event: KeyboardEvent) {
    if (event.key === "Escape") onClose();
  }

  return (
    <aside
      id="dev-panel"
      aria-label="Developer panel"
      onKeyDown={onKeyDown}
      className={cx(
        "fixed inset-x-0 bottom-0 z-40 flex h-[72vh] flex-col border-t border-rule-strong bg-panel",
        "lg:inset-y-0 lg:left-auto lg:right-0 lg:h-auto lg:w-[27rem] lg:border-l lg:border-t-0",
        "xl:sticky xl:top-0 xl:z-10 xl:h-screen xl:shrink-0",
      )}
    >
      <div className="flex items-start justify-between gap-3 border-b border-rule px-5 pb-4 pt-5">
        <div>
          <h2 className="signage text-sm font-bold">Developer</h2>
          <p className="mt-1 text-[0.8125rem] leading-snug text-porcelain-3">
            Every call through the gateway and every realtime push, newest first. Bodies and tokens are never recorded.
          </p>
        </div>
        <button
          type="button"
          onClick={onClose}
          className="grid size-9 shrink-0 place-items-center rounded-md text-porcelain-2 hover:bg-panel-raised hover:text-porcelain"
          aria-label="Close developer panel"
        >
          <CloseIcon className="size-4" />
        </button>
      </div>

      <div className="flex flex-wrap items-center justify-between gap-2 border-b border-rule px-5 py-3">
        <div role="group" aria-label="Show" className="flex gap-1">
          {(["all", "http", "push"] as const).map((value) => (
            <button
              key={value}
              type="button"
              aria-pressed={filter === value}
              onClick={() => setFilter(value)}
              className={cx(
                "signage min-h-8 rounded-md border px-2.5 text-[0.6875rem] font-bold",
                filter === value ? "border-porcelain text-porcelain" : "border-transparent text-porcelain-3 hover:text-porcelain",
              )}
            >
              {value === "all" ? "All" : value === "http" ? "HTTP" : "Realtime"}
            </button>
          ))}
        </div>
        <div className="flex gap-1">
          <button
            type="button"
            aria-pressed={paused}
            onClick={() => devBus.setPaused(!paused)}
            className="signage inline-flex min-h-8 items-center gap-1.5 rounded-md border border-rule-strong px-2.5 text-[0.6875rem] font-bold text-porcelain-2 hover:border-porcelain-3 hover:text-porcelain"
          >
            {paused ? <PlayIcon className="size-3.5" /> : <PauseIcon className="size-3.5" />}
            {paused ? "Resume" : "Pause"}
          </button>
          <button
            type="button"
            onClick={() => devBus.clear()}
            disabled={entries.length === 0}
            className="signage inline-flex min-h-8 items-center gap-1.5 rounded-md border border-rule-strong px-2.5 text-[0.6875rem] font-bold text-porcelain-2 hover:border-porcelain-3 hover:text-porcelain disabled:cursor-not-allowed disabled:opacity-50"
          >
            <ClearIcon className="size-3.5" />
            Clear
          </button>
        </div>
      </div>

      {paused && (
        <p className="border-b border-rule px-5 py-2 text-[0.8125rem] text-porcelain-2">Paused: new calls and pushes are not recorded.</p>
      )}

      <div className="min-h-0 flex-1 overflow-y-auto">
        {shown.length === 0 ? (
          <div className="px-5 py-8 text-sm leading-relaxed text-porcelain-3">
            <p>Nothing recorded yet.</p>
            <p className="mt-2">
              Move money, register a customer or open the wallet: each request appears here with its status and timing, and each
              push from Realtime as it arrives. Press <kbd className="rounded border border-rule-strong px-1 font-mono text-porcelain-2">`</kbd> to
              open or close this panel.
            </p>
          </div>
        ) : (
          <ol aria-label="Journal" className="divide-y divide-rule font-mono text-[0.75rem]">
            {shown.map((entry) => (
              <JournalRow key={`${entry.kind}-${entry.id}`} entry={entry} />
            ))}
          </ol>
        )}
      </div>
    </aside>
  );
}

const time = (at: number) => {
  const date = new Date(at);
  return `${date.toLocaleTimeString(undefined, { hour12: false })}.${String(date.getMilliseconds()).padStart(3, "0")}`;
};

function JournalRow({ entry }: { entry: JournalEntry }) {
  return (
    <li className="px-5 py-3">
      {entry.kind === "http" ? <HttpRow entry={entry} /> : entry.kind === "push" ? <PushRow entry={entry} /> : <SocketRow entry={entry} />}
    </li>
  );
}

const viaLabel: Record<HttpEntry["via"], string> = {
  gateway: "via gateway",
  direct: "sandbox, direct",
  app: "this app",
  storage: "object storage",
};

function HttpRow({ entry }: { entry: HttpEntry }) {
  const failed = entry.status !== null && (entry.status === 0 || entry.status >= 400);
  return (
    <>
      <div className="flex items-center gap-2.5">
        <LineChip line={entry.line} className="w-3.5" />
        <span className="font-bold text-porcelain">{entry.method}</span>
        <span className="min-w-0 flex-1 truncate text-porcelain-2" title={entry.path}>
          {entry.path}
        </span>
        <span className={cx("font-bold", failed ? "text-alert-text" : entry.status === null ? "text-porcelain-3" : "text-porcelain")}>
          {entry.status === null ? "…" : entry.status === 0 ? "ERR" : entry.status}
        </span>
        <span className="w-14 text-right tabular-nums text-porcelain-3">{entry.durationMs === null ? "" : `${entry.durationMs} ms`}</span>
      </div>
      <dl className="mt-1.5 grid grid-cols-[max-content_minmax(0,1fr)] gap-x-3 gap-y-0.5 pl-6 text-porcelain-3">
        <dt className="sr-only">Time</dt>
        <dd className="col-span-2">
          {time(entry.at)} · {viaLabel[entry.via]}
          {entry.replayed && <span className="text-porcelain"> · replayed</span>}
        </dd>
        {entry.idempotencyKey && <Pair name="Idempotency-Key" value={entry.idempotencyKey} />}
        {entry.correlationId && <Pair name="X-Correlation-Id" value={entry.correlationId} />}
        {entry.traceparent && <Pair name="traceparent" value={entry.traceparent} />}
      </dl>
    </>
  );
}

function Pair({ name, value }: { name: string; value: string }) {
  return (
    <>
      <dt>{name}</dt>
      <dd className="truncate text-porcelain-2" title={value}>
        {value}
      </dd>
    </>
  );
}

function PushRow({ entry }: { entry: PushEntry }) {
  return (
    <>
      <div className="flex items-center gap-2.5">
        <LineChip line={entry.line} className="w-3.5" />
        <span className="font-bold text-porcelain">PUSH</span>
        <span className="min-w-0 flex-1 truncate text-porcelain-2">{entry.event}</span>
        {entry.status && <span className={cx("font-bold", /reject|fail|declin/i.test(entry.status) ? "text-alert-text" : "text-porcelain")}>{entry.status}</span>}
      </div>
      <dl className="mt-1.5 grid grid-cols-[max-content_minmax(0,1fr)] gap-x-3 gap-y-0.5 pl-6 text-porcelain-3">
        <dt className="sr-only">Time</dt>
        <dd className="col-span-2">{time(entry.at)} · realtime</dd>
        {entry.ids.map((id) => (
          <Pair key={id.name} name={id.name} value={id.value} />
        ))}
      </dl>
    </>
  );
}

function SocketRow({ entry }: { entry: SocketEntry }) {
  return (
    <div className="flex items-center gap-2.5">
      <LineChip line="system" className="w-3.5" />
      <span className="font-bold text-porcelain">WS</span>
      <span className="min-w-0 flex-1 truncate text-porcelain-2">
        {entry.state === "open" ? "connected" : "closed"} {entry.path}
      </span>
      <span className="text-porcelain-3">{time(entry.at)}</span>
    </div>
  );
}
