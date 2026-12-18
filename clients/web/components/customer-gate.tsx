"use client";

import Link from "next/link";
import type { ReactNode } from "react";
import { useIdentity } from "@/lib/client/identity";
import { Card, Spinner } from "./ui";

/**
 * Renders `children(customerId)` once there is a customer to act as; otherwise explains what to do first
 * (sign in, or register through onboarding).
 */
export function CustomerGate({ children }: { children: (customerId: string) => ReactNode }) {
  const identity = useIdentity();

  if (!identity.ready) return <Spinner label="Loading…" />;

  if (identity.mode === "chabi" && !identity.user) {
    return (
      <Card>
        <p className="text-sm">
          <Link href="/sign-in" className="font-semibold text-porcelain underline decoration-porcelain-3 underline-offset-4 hover:decoration-porcelain">
            Sign in
          </Link>{" "}
          to continue.
        </p>
      </Card>
    );
  }

  if (!identity.customerId) {
    return (
      <Card>
        <p className="text-sm">
          No customer yet.{" "}
          <Link href="/onboarding" className="font-semibold text-porcelain underline decoration-porcelain-3 underline-offset-4 hover:decoration-porcelain">
            Register for KYC
          </Link>{" "}
          first{identity.mode === "none" ? ", or pick a demo customer in the header" : ""}.
        </p>
      </Card>
    );
  }

  return <>{children(identity.customerId)}</>;
}
