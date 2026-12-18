"use client";

import Link from "next/link";
import type { ReactNode } from "react";
import { useCustomer, useWallet } from "@/lib/client/hooks";
import { useIdentity } from "@/lib/client/identity";
import { ArrowRightIcon } from "./icons";
import { NetworkMap, NetworkMapTall, caseInk, cases, type CaseId, type Position } from "./network-map";
import { Card, Money, PageHeader, Spinner, cx } from "./ui";

type StepState = "done" | "current" | "waiting" | "failed";

const caseNotes: Record<CaseId, string> = {
  onboarding: "Register; Screening checks the name; KYC verifies; Wallet opens a wallet.",
  rejected: "A name on the sanctions list: KYC rejects, no wallet opens.",
  "top-up": "Pending until the card gateway answers over Kafka, then credited once.",
  transfer: "Held while Screening checks it, then both wallets are posted.",
  withdrawal: "Held while Payout pays the bank, retried with backoff.",
  failure: "Screening or the bank says no: the hold is released.",
};

/** The network of the six cases, and where this customer is on it. */
export function Overview() {
  const identity = useIdentity();
  const customer = useCustomer(identity.customerId);
  const verified = customer.data?.status === "Verified";
  const wallet = useWallet(identity.customerId, verified);

  const signedIn = identity.mode === "none" || identity.user !== null;
  const registered = identity.customerId !== null;
  const status = customer.data?.status;

  const here: Position | null = !identity.ready
    ? null
    : wallet.data
      ? "wallet"
      : status === "Verified"
        ? "verified"
        : status === "Rejected"
          ? "rejected"
          : registered
            ? "screening"
            : "register";

  const steps: { title: string; body: ReactNode; state: StepState }[] = [
    ...(identity.mode === "chabi"
      ? [
          {
            title: "Sign in",
            body: signedIn ? "Signed in with Chabi." : <TextLink href="/sign-in">Sign in or create an account</TextLink>,
            state: (signedIn ? "done" : "current") as StepState,
          },
        ]
      : []),
    {
      title: "Register with KYC",
      body: registered ? "Your details are with KYC." : <TextLink href="/onboarding">Register</TextLink>,
      state: registered ? "done" : signedIn ? "current" : "waiting",
    },
    {
      title: "Screening and verification",
      body:
        status === "Verified"
          ? "Verified."
          : status === "Rejected"
            ? `Rejected${customer.data?.rejectionReason ? `: ${customer.data.rejectionReason}` : "."}`
            : registered
              ? "Screening is checking your name."
              : "Screening checks your name against a sanctions list.",
      state: status === "Verified" ? "done" : status === "Rejected" ? "failed" : registered ? "current" : "waiting",
    },
    {
      title: "Wallet opened",
      body: wallet.data ? (
        <>
          Available <Money minor={wallet.data.availableBalance} />. <TextLink href="/wallet">Open wallet</TextLink>
        </>
      ) : verified ? (
        "Opening…"
      ) : (
        "Opens automatically once you are verified."
      ),
      state: wallet.data ? "done" : verified ? "current" : "waiting",
    },
    {
      title: "Move money",
      body: "Top up, send to another customer, withdraw to a bank. Every request carries an Idempotency-Key.",
      state: wallet.data ? "current" : "waiting",
    },
  ];

  return (
    <>
      <PageHeader
        title="Your wallet, end to end"
        description="Six cases, one network. Each line is a saga across microservices that talk only through Kafka: KYC and Screening, the Wallet and its card gateway, Payout and the bank. Pick a case to ride it."
      />
      <section aria-label="Network map" data-card className="-mx-4 rounded-none border-y border-rule bg-panel px-2 py-4 sm:mx-0 sm:rounded-xl sm:border sm:px-4 sm:py-6">
        <div className="hidden sm:block">
          <NetworkMap here={here} />
        </div>
        <div className="sm:hidden">
          <NetworkMapTall here={here} />
        </div>
      </section>

      <div className="mt-6 grid gap-6 @[60rem]:grid-cols-[minmax(0,0.85fr)_minmax(0,1.15fr)] [&>*]:min-w-0">
        <Card title="Your journey">
          {!identity.ready ? (
            <Spinner label="Loading…" />
          ) : (
            <ol className="grid">
              {steps.map((step, index) => (
                <li key={step.title} className="relative flex gap-4 pb-6 last:pb-0">
                  {index < steps.length - 1 && (
                    <span
                      aria-hidden
                      className={cx("absolute left-[11px] top-6 h-[calc(100%-1.5rem)] w-1 rounded-full", step.state === "done" ? "bg-porcelain" : "bg-porcelain-4")}
                    />
                  )}
                  <StepMarker index={index + 1} state={step.state} />
                  <div className="min-w-0">
                    <p className={cx("font-bold leading-6", step.state === "waiting" && "text-porcelain-3", step.state === "failed" && "text-alert-text")}>
                      {step.title}
                    </p>
                    <div className="mt-0.5 text-sm leading-relaxed text-porcelain-2">{step.body}</div>
                  </div>
                </li>
              ))}
            </ol>
          )}
          {identity.mode === "none" && (
            <p className="mt-6 border-t border-rule pt-4 text-[0.8125rem] leading-relaxed text-porcelain-3">
              Sign-in is off (AUTH_MODE=none): pick or create a demo customer under Acting as. Create two to try a transfer.
            </p>
          )}
        </Card>

        <Card title="The six cases">
          <ul className="divide-y divide-rule">
            {cases.map((item) => (
              <li key={item.id}>
                <Link
                  href={item.href}
                  className="group flex items-center gap-4 rounded-md py-3 transition-colors hover:bg-panel-raised sm:px-2"
                >
                  {item.line === "alert" ? (
                    <span aria-hidden className="w-7 shrink-0 border-t-[3px] border-dashed border-alert" />
                  ) : (
                    <span aria-hidden className="h-1 w-7 shrink-0 rounded-full" style={{ background: caseInk(item.line) }} />
                  )}
                  <span className="min-w-0 flex-1">
                    <span className="block font-bold">{item.name}</span>
                    <span className="block text-sm text-porcelain-3">{caseNotes[item.id]}</span>
                  </span>
                  <ArrowRightIcon className="size-4 shrink-0 text-porcelain-3 transition-transform duration-150 group-hover:translate-x-0.5 group-hover:text-porcelain" />
                </Link>
              </li>
            ))}
          </ul>
        </Card>
      </div>
    </>
  );
}

function TextLink({ href, children }: { href: string; children: ReactNode }) {
  return (
    <Link href={href} className="font-semibold text-porcelain underline decoration-porcelain-3 underline-offset-4 hover:decoration-porcelain">
      {children}
    </Link>
  );
}

const stateLabels: Record<StepState, string> = { done: "done", current: "in progress", waiting: "not started", failed: "failed" };

/** A station on the customer's own line: passed (filled), here (ring with a pulse), ahead (dim), failed (scarlet). */
function StepMarker({ index, state }: { index: number; state: StepState }) {
  return (
    <span className="relative grid size-[26px] shrink-0 place-items-center">
      {state === "current" && <span aria-hidden className="station-pulse absolute inset-0 rounded-full border-2 border-porcelain" />}
      <span
        aria-hidden
        className={cx(
          "relative z-10 grid size-[26px] place-items-center rounded-full border-[3px]",
          state === "done" && "border-midnight bg-porcelain",
          state === "current" && "border-porcelain bg-panel",
          state === "waiting" && "border-porcelain-4 bg-panel",
          state === "failed" && "border-alert bg-panel text-alert-text",
        )}
      >
        {state === "failed" && (
          <svg viewBox="0 0 8 8" className="size-2.5" stroke="currentColor" strokeWidth={1.8} strokeLinecap="round">
            <path d="m1 1 6 6M7 1 1 7" />
          </svg>
        )}
      </span>
      <span className="sr-only">
        Step {index}, {stateLabels[state]}
      </span>
    </span>
  );
}
