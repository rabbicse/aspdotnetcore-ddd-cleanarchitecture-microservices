"use client";

import Link from "next/link";
import { useState, type FormEvent } from "react";
import { post } from "@/lib/client/session-api";
import { describeWebAuthnError, getCredential } from "@/lib/webauthn";
import { useWebAuthnSupported } from "@/lib/client/use-webauthn";
import { AuthFrame } from "./auth-frame";
import { Button, Card, ErrorNotice, Field, Input, Notice } from "./ui";

interface MfaRequired {
  status: "mfa_required";
  webauthn: boolean;
}

interface Challenge {
  challengeId: string;
  publicKey: Record<string, unknown>;
}

/**
 * Sign in or create an account with Chabi, then the second step for users with MFA (a code from the authenticator
 * app, a recovery code or a security key), or sign in with a passkey and no password. The route handlers keep the
 * tokens (and, between the two steps, Chabi's mfa_token) in httpOnly cookies.
 */
export function SignInForm({ returnTo }: { returnTo: string }) {
  const [register, setRegister] = useState(false);
  const [mfa, setMfa] = useState<MfaRequired | null>(null);
  const [busy, setBusy] = useState<"password" | "mfa" | "key" | "passkey" | null>(null);
  const [error, setError] = useState<unknown>(null);
  const passkeys = useWebAuthnSupported();

  function signedIn() {
    // A full navigation, not router.replace: the client router may hold a prefetched answer for the target from
    // before the sign-in (proxy.ts's redirect to /sign-in), and every component should start from the new session.
    window.location.assign(returnTo);
  }

  async function run(kind: NonNullable<typeof busy>, action: () => Promise<void>) {
    setBusy(kind);
    setError(null);
    try {
      await action();
    } catch (caught) {
      const browserError = describeWebAuthnError(caught);
      setError(browserError ? new Error(browserError) : caught);
    } finally {
      setBusy(null);
    }
  }

  function submitPassword(event: FormEvent<HTMLFormElement>) {
    event.preventDefault();
    const form = new FormData(event.currentTarget);
    void run("password", async () => {
      const answer = await post<MfaRequired>(register ? "/api/session/register" : "/api/session/login", {
        name: form.get("name") ?? "",
        email: form.get("email"),
        password: form.get("password"),
      });
      if (answer.data?.status === "mfa_required") setMfa(answer.data);
      else signedIn();
    });
  }

  function submitCode(event: FormEvent<HTMLFormElement>) {
    event.preventDefault();
    const form = new FormData(event.currentTarget);
    void run("mfa", async () => {
      await post("/api/session/mfa", { code: String(form.get("code") ?? ""), rememberDevice: form.get("remember") === "on" });
      signedIn();
    });
  }

  function signInWithSecurityKey(rememberDevice: boolean) {
    void run("key", async () => {
      const challenge = (await post<Challenge>("/api/session/mfa/webauthn")).data!;
      const credential = await getCredential(challenge.publicKey);
      await post("/api/session/mfa", { webauthnChallengeId: challenge.challengeId, credential, rememberDevice });
      signedIn();
    });
  }

  function signInWithPasskey() {
    void run("passkey", async () => {
      const challenge = (await post<Challenge>("/api/session/passkey/start")).data!;
      const credential = await getCredential(challenge.publicKey);
      await post("/api/session/passkey/finish", { challengeId: challenge.challengeId, credential });
      signedIn();
    });
  }

  if (mfa) {
    return (
      <AuthFrame title="Two-step sign-in" description="Your password was right. Now prove it is you with your second step.">
        <Card>
          <form onSubmit={submitCode} className="flex flex-col gap-4">
            <Field label="Authentication code" hint="The 6-digit code from your authenticator app, or one of your recovery codes.">
              {(props) => (
                <Input {...props} name="code" autoComplete="one-time-code" inputMode="text" autoFocus required maxLength={32} />
              )}
            </Field>
            <label className="flex items-center gap-2 text-sm">
              <input type="checkbox" name="remember" className="size-4 accent-porcelain" />
              Remember this browser (skip this step here for a while)
            </label>
            <ErrorNotice error={error} />
            <Button type="submit" busy={busy === "mfa"}>
              Verify
            </Button>
            {mfa.webauthn && passkeys && (
              <Button
                type="button"
                variant="secondary"
                busy={busy === "key"}
                onClick={(event) => {
                  const form = event.currentTarget.form;
                  signInWithSecurityKey(!!form && new FormData(form).get("remember") === "on");
                }}
              >
                Use a security key
              </Button>
            )}
          </form>
        </Card>
        <p className="mt-4 text-center text-sm text-porcelain-3">
          <button
            type="button"
            className="font-semibold text-porcelain underline decoration-porcelain-3 underline-offset-4 hover:decoration-porcelain"
            onClick={() => {
              setMfa(null);
              setError(null);
            }}
          >
            Start over
          </button>
        </p>
      </AuthFrame>
    );
  }

  return (
    <AuthFrame title={register ? "Create an account" : "Sign in"} description="Through Chabi, the platform's identity provider.">
      <Card>
        <form onSubmit={submitPassword} className="flex flex-col gap-4">
          {register && (
            <Field label="Name" hint="Shown in Chabi only. KYC asks for your legal name separately.">
              {(props) => <Input {...props} name="name" autoComplete="name" />}
            </Field>
          )}
          <Field label="Email">
            {(props) => <Input {...props} name="email" type="email" autoComplete={register ? "email" : "username webauthn"} required />}
          </Field>
          <Field label="Password">
            {(props) => (
              <Input
                {...props}
                name="password"
                type="password"
                autoComplete={register ? "new-password" : "current-password"}
                minLength={register ? 8 : undefined}
                required
              />
            )}
          </Field>
          <ErrorNotice error={error} />
          {register && (
            <Notice>We email you a link to confirm your address. You can sign in straight away.</Notice>
          )}
          <Button type="submit" busy={busy === "password"}>
            {register ? "Create account" : "Sign in"}
          </Button>
          {!register && passkeys && (
            <Button type="button" variant="secondary" busy={busy === "passkey"} onClick={signInWithPasskey}>
              Sign in with a passkey
            </Button>
          )}
        </form>
      </Card>
      <div className="mt-5 flex flex-col items-center gap-2.5 text-sm text-porcelain-3">
        {!register && (
          <Link href="/forgot-password" className="font-semibold text-porcelain underline decoration-porcelain-3 underline-offset-4 hover:decoration-porcelain">
            Forgot your password?
          </Link>
        )}
        <p>
          {register ? "Already have an account?" : "New here?"}{" "}
          <button
            type="button"
            className="font-semibold text-porcelain underline decoration-porcelain-3 underline-offset-4 hover:decoration-porcelain"
            onClick={() => {
              setRegister(!register);
              setError(null);
            }}
          >
            {register ? "Sign in" : "Create an account"}
          </button>
        </p>
      </div>
    </AuthFrame>
  );
}
