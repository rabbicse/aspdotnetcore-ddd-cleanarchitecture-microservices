import type { Metadata } from "next";
import { redirect } from "next/navigation";
import { ResetPasswordForm } from "@/components/account-recovery";
import { authMode } from "@/lib/server/config";

export const metadata: Metadata = { title: "Choose a new password" };

/** The link in Chabi's reset email (CHABI_PASSWORD_RESET_URL): /reset-password?token=chp_… */
export default async function ResetPasswordPage({ searchParams }: PageProps<"/reset-password">) {
  if (authMode() !== "chabi") redirect("/");
  const { token } = await searchParams;
  return <ResetPasswordForm token={typeof token === "string" ? token : ""} />;
}
