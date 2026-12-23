"use client";

import Link from "next/link";
import type { ReactNode } from "react";
import { useCustomer, useWallet } from "@/lib/client/hooks";
import { useIdentity } from "@/lib/client/identity";
import { AlertIcon, ArrowRightIcon, BankIcon, CloseIcon, IdentityIcon, SendIcon, TopUpIcon } from "./icons";
import { NetworkMap, NetworkMapTall, cases, type CaseId, type Position } from "./network-map";
import { Card, Money, MoneyChip, PageHeader, Spinner, cx, tintOf } from "./ui";

type StepState = "done" | "current" | "waiting" | "failed";

const caseNotes: Record<CaseId, string> = {
  onboarding: "Register; Screening checks the name; KYC verifies; Wallet opens a wallet.",
  rejected: "A name on the sanctions list: KYC rejects, no wallet opens.",
  "top-up": "Pending until the card gateway answers over Kafka, then credited once.",
  transfer: "Held while Screening checks it, then both wallets are posted.",
  withdrawal: "Held while Payout pays the bank, retried with backoff.",
  failure: "Screening or the bank says no: the hold is released.",
};

const caseIcons = {
  onboarding: IdentityIcon,
  rejected: CloseIcon,
  "top-up": TopUpIcon,
  transfer: SendIcon,
  withdrawal: BankIcon,
  failure: AlertIcon,
} satisfies Record<CaseId, unknown>;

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
        description="Six cases, one wallet. Each line is a saga across microservices that talk only through Kafka. Pick a case to try it."
      />
      <section aria-label="Network map" data-card className="card-shadow rounded-card bg-card px-2 py-4 sm:px-5 sm:py-5">
        <div className="hidden sm:block">
          <NetworkMap here={here} />
        </div>
        <div className="sm:hidden">
          <NetworkMapTall here={here} />
        </div>
      </section>

      <div className="mt-5 grid items-start gap-5 @[60rem]:grid-cols-[minmax(0,0.85fr)_minmax(0,1.15fr)] @[100rem]:grid-cols-[minmax(0,0.7fr)_minmax(0,1.3fr)] [&>*]:min-w-0">
        <Card title="Your journey" tint="id">
          {!identity.ready ? (
            <Spinner label="Loading…" />
          ) : (
            <ol data-money="id" className="grid">
              {steps.map((step, index) => (
                <li key={step.title} className="relative flex gap-4 pb-6 last:pb-0">
                  {index < steps.length - 1 && (
                    <span
                      aria-hidden
                      className={cx("absolute left-[11px] top-6 h-[calc(100%-1.5rem)] w-1 rounded-full", step.state === "done" ? "bg-m-line" : "bg-track")}
                    />
                  )}
                  <StepMarker index={index + 1} state={step.state} />
                  <div className="min-w-0">
                    <p className={cx("font-bold leading-6", step.state === "waiting" && "text-fg-3", step.state === "failed" && "text-alert-text")}>
                      {step.title}
                    </p>
                    <div className="mt-0.5 text-[0.9375rem] leading-relaxed text-fg-2">{step.body}</div>
                  </div>
                </li>
              ))}
            </ol>
          )}
          {identity.mode === "none" && (
            <p className="mt-6 border-t border-rule pt-4 text-[0.8125rem] leading-relaxed text-fg-3">
              Sign-in is off (AUTH_MODE=none): pick or create a demo customer under Acting as. Create two to try a transfer.
            </p>
          )}
        </Card>

        <section aria-labelledby="six-cases">
          <h2 id="six-cases" className="sr-only">
            The six cases
          </h2>
          <ul className="grid gap-4 sm:grid-cols-2 @[100rem]:grid-cols-3">
            {cases.map((item) => {
              const tint = item.line === "alert" ? "alert" : tintOf(item.line);
              return (
                <li key={item.id}>
                  <Link
                    href={item.href}
                    data-money={tint}
                    className="m-tile group flex h-full flex-col gap-3 rounded-card p-5 transition-shadow duration-150 hover:shadow-[0_0_0_2px_var(--m-line)]"
                  >
                    <span className="flex items-center justify-between">
                      <MoneyChip tint={tint} icon={caseIcons[item.id]} />
                      <ArrowRightIcon className="size-5 transition-transform duration-150 group-hover:translate-x-1" />
                    </span>
                    <span>
                      <span className="block text-[1.1875rem] font-bold leading-tight tracking-tight">{item.name}</span>
                      <span className="mt-1 block text-[0.9375rem] leading-snug">{caseNotes[item.id]}</span>
                    </span>
                  </Link>
                </li>
              );
            })}
          </ul>
        </section>
      </div>
    </>
  );
}

function TextLink({ href, children }: { href: string; children: ReactNode }) {
  return (
    <Link href={href} className="font-semibold text-fg underline decoration-fg-3 underline-offset-4 hover:decoration-fg">
      {children}
    </Link>
  );
}

const stateLabels: Record<StepState, string> = { done: "done", current: "in progress", waiting: "not started", failed: "failed" };

/** A step: done (filled, ticked), here (a ring with a pulse), ahead (dim), failed (a cross). */
function StepMarker({ index, state }: { index: number; state: StepState }) {
  return (
    <span className="relative grid size-[26px] shrink-0 place-items-center">
      {state === "current" && <span aria-hidden className="station-pulse absolute inset-0 rounded-full border-2 border-m-line" />}
      <span
        aria-hidden
        className={cx(
          "relative z-10 grid size-[26px] place-items-center rounded-full border-[3px]",
          state === "done" && "border-m-line bg-m-line text-card",
          state === "current" && "border-m-line bg-card",
          state === "waiting" && "border-track bg-card",
          state === "failed" && "border-alert bg-alert text-card",
        )}
      >
        {(state === "failed" || state === "done") && (
          <svg viewBox="0 0 8 8" className="size-3" fill="none" stroke="currentColor" strokeWidth={1.6} strokeLinecap="round" strokeLinejoin="round">
            <path d={state === "failed" ? "m1.5 1.5 5 5M6.5 1.5l-5 5" : "m1 4.5 2 2 4-4.5"} />
          </svg>
        )}
      </span>
      <span className="sr-only">
        Step {index}, {stateLabels[state]}
      </span>
    </span>
  );
}
