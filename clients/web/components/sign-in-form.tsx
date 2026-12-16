"use client";

import { useRouter } from "next/navigation";
import { useState, type FormEvent } from "react";
import { ApiError, type ProblemDetails } from "@/lib/api/http";
import { useIdentity } from "@/lib/client/identity";
import { Button, Card, ErrorNotice, Field, Input } from "./ui";

/** Sign in or create an account with Chabi. The route handler keeps the tokens in httpOnly cookies. */
export function SignInForm() {
  const [register, setRegister] = useState(false);
  const [busy, setBusy] = useState(false);
  const [error, setError] = useState<unknown>(null);
  const identity = useIdentity();
  const router = useRouter();

  async function submit(event: FormEvent<HTMLFormElement>) {
    event.preventDefault();
    const form = new FormData(event.currentTarget);
    setBusy(true);
    setError(null);
    try {
      const response = await fetch(register ? "/api/session/register" : "/api/session/login", {
        method: "POST",
        headers: { "Content-Type": "application/json" },
        body: JSON.stringify({ name: form.get("name") ?? "", email: form.get("email"), password: form.get("password") }),
      });
      if (!response.ok) {
        const problem = (await response.json().catch(() => ({}))) as ProblemDetails;
        throw new ApiError(response.status, problem);
      }
      await identity.reloadSession();
      router.push("/");
    } catch (caught) {
      setError(caught);
    } finally {
      setBusy(false);
    }
  }

  return (
    <div className="mx-auto max-w-md">
      <h1 className="mb-1 text-2xl font-semibold tracking-tight">{register ? "Create an account" : "Sign in"}</h1>
      <p className="mb-6 text-sm text-muted">Through Chabi, the platform&apos;s identity provider.</p>
      <Card>
        <form onSubmit={submit} className="flex flex-col gap-4">
          {register && (
            <Field label="Name" hint="Shown in Chabi only. KYC asks for your legal name separately.">
              {(props) => <Input {...props} name="name" autoComplete="name" />}
            </Field>
          )}
          <Field label="Email">
            {(props) => <Input {...props} name="email" type="email" autoComplete="email" required />}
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
          <Button type="submit" busy={busy}>
            {register ? "Create account" : "Sign in"}
          </Button>
        </form>
      </Card>
      <p className="mt-4 text-center text-sm text-muted">
        {register ? "Already have an account?" : "New here?"}{" "}
        <button
          type="button"
          className="font-medium text-accent hover:underline"
          onClick={() => {
            setRegister(!register);
            setError(null);
          }}
        >
          {register ? "Sign in" : "Create an account"}
        </button>
      </p>
    </div>
  );
}
