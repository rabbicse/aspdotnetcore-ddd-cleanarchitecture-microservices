"use client";

import { Fragment, useRef, useState, type KeyboardEvent, type ReactNode } from "react";
import { MoneyChip, cx, type Tint } from "../ui";

type Tab = "top-up" | "send" | "withdraw";

const tabs: { id: Tab; label: string; note: string; tint: Tint }[] = [
  { id: "top-up", label: "Top up", note: "From your card", tint: "in" },
  { id: "send", label: "Send", note: "To another customer", tint: "out" },
  { id: "withdraw", label: "Withdraw", note: "To a bank account", tint: "bank" },
];

/**
 * Move money: three tiles in their money's colour (green in, amber out, blue to the bank) that are the tabs. Arrow keys move between them (WAI-ARIA tabs
 * pattern); only the chosen form is mounted. Choosing a tab, even the one already open, starts afresh with an empty
 * form (a finished operation's board gives way to it).
 */
export function MoveMoney({ topUp, send, withdraw }: { topUp: ReactNode; send: ReactNode; withdraw: ReactNode }) {
  const [tab, setTab] = useState<Tab>("top-up");
  const [round, setRound] = useState(0);
  const refs = useRef<Record<Tab, HTMLButtonElement | null>>({ "top-up": null, send: null, withdraw: null });

  function onKeyDown(event: KeyboardEvent<HTMLDivElement>) {
    const index = tabs.findIndex((item) => item.id === tab);
    const next =
      event.key === "ArrowRight" || event.key === "ArrowDown" ? (index + 1) % tabs.length : event.key === "ArrowLeft" || event.key === "ArrowUp" ? (index + tabs.length - 1) % tabs.length : event.key === "Home" ? 0 : event.key === "End" ? tabs.length - 1 : -1;
    if (next < 0) return;
    event.preventDefault();
    setTab(tabs[next].id);
    setRound((count) => count + 1);
    refs.current[tabs[next].id]?.focus();
  }

  return (
    <section data-card aria-labelledby="move-money-title" className="card-shadow @container rounded-card bg-card p-5 sm:p-6">
      <h2 id="move-money-title" className="mb-4 text-[1.1875rem] font-bold tracking-tight">
        Move money
      </h2>
      <div role="tablist" aria-label="Move money" onKeyDown={onKeyDown} className="mb-6 grid grid-cols-3 gap-2.5 @[36rem]:gap-4">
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
              data-money={item.tint}
              aria-selected={selected}
              aria-controls={`panel-${item.id}`}
              tabIndex={selected ? 0 : -1}
              onClick={() => {
                setTab(item.id);
                setRound((count) => count + 1);
              }}
              className={cx(
                "m-tile flex min-h-24 flex-col items-center justify-center gap-2 rounded-2xl px-2 py-3 text-base font-bold leading-tight transition-shadow duration-150 @[36rem]:min-h-0 @[36rem]:flex-row @[36rem]:justify-start @[36rem]:gap-3.5 @[36rem]:px-4",
                selected ? "shadow-[0_0_0_3px_var(--card),0_0_0_5px_var(--fg)]" : "hover:shadow-[0_0_0_2px_var(--m-line)]",
              )}
            >
              <MoneyChip tint={item.tint} className="tile-chip" />
              <span className="text-left">
                {item.label}
                <span aria-hidden className="hidden text-[0.875rem] font-medium @[36rem]:block">
                  {item.note}
                </span>
              </span>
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
