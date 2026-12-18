import type { Metadata } from "next";
import { redirect } from "next/navigation";
import { SignInForm } from "@/components/sign-in-form";
import { safeReturnTo } from "@/lib/return-to";
import { authMode } from "@/lib/server/config";

export const metadata: Metadata = { title: "Sign in" };

export default async function SignInPage({ searchParams }: PageProps<"/sign-in">) {
  // With auth off there is nothing to sign in to: the header's demo-customer picker stands in.
  if (authMode() !== "chabi") redirect("/");
  const { returnTo } = await searchParams;
  return <SignInForm returnTo={safeReturnTo(returnTo)} />;
}
