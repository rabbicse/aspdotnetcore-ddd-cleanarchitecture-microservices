"use client";

import { Fragment, useRef, useState, type KeyboardEvent, type ReactNode } from "react";
import type { Line } from "@/lib/devbus";
import { cx, lineInk } from "../ui";

type Tab = "top-up" | "send" | "withdraw";

const tabs: { id: Tab; label: string; line: Line }[] = [
  { id: "top-up", label: "Top up", line: "in" },
  { id: "send", label: "Send", line: "out" },
  { id: "withdraw", label: "Withdraw", line: "bank" },
];

/**
 * Move money: three porcelain-outlined tabs, each carrying its line's ink (green in, amber out, cobalt to the bank).
 * Arrow keys move between tabs (WAI-ARIA tabs pattern); only the chosen form is mounted. Choosing a tab, even the one
 * already open, starts afresh with an empty form (a finished operation's board gives way to it). `alert` draws the
 * panel's hairline scarlet: the operation on its board was refused.
 */
export function MoveMoney({ topUp, send, withdraw, alert = false }: { topUp: ReactNode; send: ReactNode; withdraw: ReactNode; alert?: boolean }) {
  const [tab, setTab] = useState<Tab>("top-up");
  const [round, setRound] = useState(0);
  const refs = useRef<Record<Tab, HTMLButtonElement | null>>({ "top-up": null, send: null, withdraw: null });

  function onKeyDown(event: KeyboardEvent<HTMLDivElement>) {
    const index = tabs.findIndex((item) => item.id === tab);
    const next =
      event.key === "ArrowRight" ? (index + 1) % tabs.length : event.key === "ArrowLeft" ? (index + tabs.length - 1) % tabs.length : event.key === "Home" ? 0 : event.key === "End" ? tabs.length - 1 : -1;
    if (next < 0) return;
    event.preventDefault();
    setTab(tabs[next].id);
    setRound((count) => count + 1);
    refs.current[tabs[next].id]?.focus();
  }

  return (
    <section
      data-card
      aria-labelledby="move-money-title"
      className={cx("rounded-xl border bg-panel p-5 transition-colors duration-200 sm:p-6", alert ? "border-alert" : "border-rule")}
    >
      <h2 id="move-money-title" className="signage mb-4 text-sm font-bold">
        Move money
      </h2>
      <div role="tablist" aria-label="Move money" onKeyDown={onKeyDown} className="mb-6 grid grid-cols-3 gap-2 sm:flex sm:gap-3">
        {tabs.map((item) => {
          const selected = tab === item.id;
          return (
            <button
              key={item.id}
              ref={(element) => {
                refs.current[item.id] = element;
              }}
              id={`tab-${item.id}`}
              role="tab"
              type="button"
              aria-selected={selected}
              aria-controls={`panel-${item.id}`}
              tabIndex={selected ? 0 : -1}
              onClick={() => {
                setTab(item.id);
                setRound((count) => count + 1);
              }}
              className={cx(
                "signage relative flex min-h-11 flex-col items-center justify-center gap-1.5 overflow-hidden whitespace-nowrap rounded-md border px-2 py-2 text-[0.8125rem] font-bold transition-colors duration-150 sm:min-w-36 sm:flex-row sm:gap-2.5 sm:px-4 sm:py-0",
                selected ? "border-porcelain bg-panel-raised text-porcelain" : "border-rule-strong text-porcelain-2 hover:border-porcelain-3 hover:text-porcelain",
              )}
            >
              <span aria-hidden className="h-1 w-4 rounded-full" style={{ background: lineInk[item.line] }} />
              {item.label}
              {selected && <span aria-hidden className="absolute inset-x-0 bottom-0 h-[3px]" style={{ background: lineInk[item.line] }} />}
            </button>
          );
        })}
      </div>
      <div role="tabpanel" id={`panel-${tab}`} aria-labelledby={`tab-${tab}`}>
        <Fragment key={round}>
          {tab === "top-up" && topUp}
          {tab === "send" && send}
          {tab === "withdraw" && withdraw}
        </Fragment>
      </div>
    </section>
  );
}
