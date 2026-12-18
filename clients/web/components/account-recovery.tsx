"use client";

import Link from "next/link";
import { useState, type FormEvent, type ReactNode } from "react";
import { post } from "@/lib/client/session-api";
import { Button, Card, ErrorNotice, Field, Input, Notice } from "./ui";

/**
 * Account recovery through Chabi: ask for a reset link, set a new password with the token from the email, confirm an
 * email address. Chabi's emails link here (CHABI_PASSWORD_RESET_URL, CHABI_EMAIL_VERIFICATION_URL; see
 * devops/compose/compose.identity.yml); with the notification overlay they show in the message sandbox.
 */

function Frame({ title, description, children }: { title: string; description: string; children: ReactNode }) {
  return (
    <div className="mx-auto max-w-md">
      <h1 className="mb-1 text-2xl font-semibold tracking-tight">{title}</h1>
      <p className="mb-6 text-sm text-muted">{description}</p>
      <Card>{children}</Card>
      <p className="mt-4 text-center text-sm">
        <Link href="/sign-in" className="font-medium text-accent hover:underline">
          Back to sign-in
        </Link>
      </p>
    </div>
  );
}

function useSubmit() {
  const [busy, setBusy] = useState(false);
  const [error, setError] = useState<unknown>(null);
  const [done, setDone] = useState(false);
  async function submit(action: () => Promise<unknown>) {
    setBusy(true);
    setError(null);
    try {
      await action();
      setDone(true);
    } catch (caught) {
      setError(caught);
    } finally {
      setBusy(false);
    }
  }
  return { busy, error, done, submit };
}

export function ForgotPasswordForm() {
  const { busy, error, done, submit } = useSubmit();

  function onSubmit(event: FormEvent<HTMLFormElement>) {
    event.preventDefault();
    const email = String(new FormData(event.currentTarget).get("email") ?? "");
    void submit(() => post("/api/session/password/forgot", { email }));
  }

  return (
    <Frame title="Forgot your password?" description="We email you a link to choose a new one. It works for an hour, once.">
      {done ? (
        <Notice tone="ok" title="Check your email">
          If an account uses that address, a reset link is on its way.
        </Notice>
      ) : (
        <form onSubmit={onSubmit} className="flex flex-col gap-4">
          <Field label="Email">{(props) => <Input {...props} name="email" type="email" autoComplete="email" required />}</Field>
          <ErrorNotice error={error} />
          <Button type="submit" busy={busy}>
            Send reset link
          </Button>
        </form>
      )}
    </Frame>
  );
}

export function ResetPasswordForm({ token }: { token: string }) {
  const { busy, error, done, submit } = useSubmit();
  const [mismatch, setMismatch] = useState(false);

  function onSubmit(event: FormEvent<HTMLFormElement>) {
    event.preventDefault();
    const form = new FormData(event.currentTarget);
    const password = String(form.get("password") ?? "");
    const same = password === String(form.get("confirm") ?? "");
    setMismatch(!same);
    if (same) void submit(() => post("/api/session/password/reset", { token, password }));
  }

  if (!token) {
    return (
      <Frame title="Choose a new password" description="Open the link from the reset email.">
        <Notice tone="warn" title="No reset token">
          This page needs the link from the email. <Link href="/forgot-password" className="underline">Ask for a new one</Link>.
        </Notice>
      </Frame>
    );
  }

  return (
    <Frame title="Choose a new password" description="Every device signed in to your account is signed out, and your passkeys are removed.">
      {done ? (
        <Notice tone="ok" title="Password changed">
          <Link href="/sign-in" className="underline">
            Sign in
          </Link>{" "}
          with your new password.
        </Notice>
      ) : (
        <form onSubmit={onSubmit} className="flex flex-col gap-4">
          <Field label="New password" hint="At least 8 characters.">
            {(props) => <Input {...props} name="password" type="password" autoComplete="new-password" minLength={8} required />}
          </Field>
          <Field label="Repeat the new password" error={mismatch ? "The two passwords differ." : undefined}>
            {(props) => <Input {...props} name="confirm" type="password" autoComplete="new-password" minLength={8} required />}
          </Field>
          <ErrorNotice error={error} />
          <Button type="submit" busy={busy}>
            Set new password
          </Button>
        </form>
      )}
    </Frame>
  );
}

export function VerifyEmail({ token }: { token: string }) {
  const confirm = useSubmit();
  const resend = useSubmit();

  function onResend(event: FormEvent<HTMLFormElement>) {
    event.preventDefault();
    const email = String(new FormData(event.currentTarget).get("email") ?? "");
    void resend.submit(() => post("/api/session/email/request", { email }));
  }

  return (
    <Frame title="Verify your email" description="Confirm that this address is yours.">
      <div className="flex flex-col gap-6">
        {token &&
          (confirm.done ? (
            <Notice tone="ok" title="Email verified">
              Thank you. Your address is confirmed.
            </Notice>
          ) : (
            // A button, not an automatic call: mail scanners that open links must not use the token up.
            <div className="flex flex-col gap-3">
              <ErrorNotice error={confirm.error} />
              <Button busy={confirm.busy} onClick={() => void confirm.submit(() => post("/api/session/email/confirm", { token }))}>
                Confirm my email address
              </Button>
            </div>
          ))}
        {(!token || confirm.error !== null) && (
          <form onSubmit={onResend} className="flex flex-col gap-4">
            <p className="text-sm text-muted">Link expired or lost? We send a new one (it works for 24 hours).</p>
            <Field label="Email">{(props) => <Input {...props} name="email" type="email" autoComplete="email" required />}</Field>
            <ErrorNotice error={resend.error} />
            {resend.done && <Notice tone="ok">If the address has an unverified account, a new link is on its way.</Notice>}
            <Button type="submit" variant="secondary" busy={resend.busy}>
              Send a new link
            </Button>
          </form>
        )}
      </div>
    </Frame>
  );
}
