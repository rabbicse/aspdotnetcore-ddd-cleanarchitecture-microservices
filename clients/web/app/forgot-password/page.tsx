import type { Metadata } from "next";
import { redirect } from "next/navigation";
import { ForgotPasswordForm } from "@/components/account-recovery";
import { authMode } from "@/lib/server/config";

export const metadata: Metadata = { title: "Forgot password" };

export default function ForgotPasswordPage() {
  if (authMode() !== "chabi") redirect("/");
  return <ForgotPasswordForm />;
}
