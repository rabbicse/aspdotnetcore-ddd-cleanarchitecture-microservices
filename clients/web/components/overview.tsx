"use client";

import Link from "next/link";
import type { ReactNode } from "react";
import { useCustomer, useWallet } from "@/lib/client/hooks";
import { useIdentity } from "@/lib/client/identity";
import { Card, Money, PageHeader, Spinner, cx } from "./ui";

type StepState = "done" | "current" | "waiting" | "failed";

/** The customer's journey through the six core cases, with where they are now. */
export function Overview() {
  const identity = useIdentity();
  const customer = useCustomer(identity.customerId);
  const verified = customer.data?.status === "Verified";
  const wallet = useWallet(identity.customerId, verified);

  const signedIn = identity.mode === "none" || identity.user !== null;
  const registered = identity.customerId !== null;
  const status = customer.data?.status;

  const steps: { title: string; body: ReactNode; state: StepState }[] = [
    ...(identity.mode === "chabi"
      ? [
          {
            title: "Sign in",
            body: signedIn ? "Signed in with Chabi." : <Link href="/sign-in" className="text-accent underline">Sign in or create an account</Link>,
            state: (signedIn ? "done" : "current") as StepState,
          },
        ]
      : []),
    {
      title: "Register with KYC",
      body: registered ? "Your details are with KYC." : <Link href="/onboarding" className="text-accent underline">Register</Link>,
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
          Available <Money minor={wallet.data.availableBalance} />.{" "}
          <Link href="/wallet" className="text-accent underline">Open wallet</Link>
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
        description="This client drives the digital-wallet showcase: KYC onboarding, AML screening, the wallet and its sagas, and the notifications they send. Each step is a different microservice; they talk only through Kafka."
      />
      {!identity.ready ? (
        <Spinner label="Loading…" />
      ) : (
        <Card>
          <ol className="grid gap-5">
            {steps.map((step, index) => (
              <li key={step.title} className="flex gap-4">
                <StepMarker index={index + 1} state={step.state} />
                <div className="pt-1">
                  <p className={cx("font-medium", step.state === "waiting" && "text-muted")}>{step.title}</p>
                  <div className="mt-0.5 text-sm text-muted">{step.body}</div>
                </div>
              </li>
            ))}
          </ol>
        </Card>
      )}
      {identity.mode === "none" && (
        <p className="mt-6 text-sm text-muted">
          Sign-in is off (AUTH_MODE=none): pick or create a demo customer in the header. Create two to try a transfer.
        </p>
      )}
    </>
  );
}

const markerStyles: Record<StepState, string> = {
  done: "bg-ok text-surface",
  current: "bg-accent text-accent-text",
  waiting: "border border-border text-muted",
  failed: "bg-bad text-surface",
};

const stateLabels: Record<StepState, string> = { done: "done", current: "in progress", waiting: "not started", failed: "failed" };

function StepMarker({ index, state }: { index: number; state: StepState }) {
  return (
    <span className={cx("grid size-8 shrink-0 place-items-center rounded-full text-sm font-semibold", markerStyles[state])}>
      <span aria-hidden>{state === "done" ? "✓" : state === "failed" ? "✕" : index}</span>
      <span className="sr-only">
        Step {index}, {stateLabels[state]}
      </span>
    </span>
  );
}
