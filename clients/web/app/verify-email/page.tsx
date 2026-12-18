import type { Metadata } from "next";
import { redirect } from "next/navigation";
import { VerifyEmail } from "@/components/account-recovery";
import { authMode } from "@/lib/server/config";

export const metadata: Metadata = { title: "Verify your email" };

/** The link in Chabi's verification email (CHABI_EMAIL_VERIFICATION_URL): /verify-email?token=chv_… */
export default async function VerifyEmailPage({ searchParams }: PageProps<"/verify-email">) {
  if (authMode() !== "chabi") redirect("/");
  const { token } = await searchParams;
  return <VerifyEmail token={typeof token === "string" ? token : ""} />;
}
