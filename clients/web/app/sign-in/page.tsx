import type { Metadata } from "next";
import { redirect } from "next/navigation";
import { SignInForm } from "@/components/sign-in-form";
import { authMode } from "@/lib/server/config";

export const metadata: Metadata = { title: "Sign in" };

export default function SignInPage() {
  // With auth off there is nothing to sign in to: the header's demo-customer picker stands in.
  if (authMode() !== "chabi") redirect("/");
  return <SignInForm />;
}
