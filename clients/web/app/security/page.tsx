import type { Metadata } from "next";
import { redirect } from "next/navigation";
import { SecurityScreen } from "@/components/security";
import { authMode } from "@/lib/server/config";

export const metadata: Metadata = { title: "Security" };

/** Chabi mode only: two-step sign-in, security keys, passkeys, password and sessions. */
export default function SecurityPage() {
  if (authMode() !== "chabi") redirect("/");
  return <SecurityScreen />;
}
