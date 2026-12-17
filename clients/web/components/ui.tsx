"use client";

import type { ButtonHTMLAttributes, InputHTMLAttributes, ReactNode, SelectHTMLAttributes } from "react";
import { useId } from "react";
import { ApiError } from "@/lib/api/http";
import { formatMoney } from "@/lib/money";

/** Small, unopinionated building blocks. Everything is styled with the tokens in app/globals.css. */

export function cx(...classes: (string | false | null | undefined)[]): string {
  return classes.filter(Boolean).join(" ");
}

type ButtonVariant = "primary" | "secondary" | "danger" | "ghost";

const buttonStyles: Record<ButtonVariant, string> = {
  primary: "bg-accent text-accent-text hover:bg-accent-hover border-transparent",
  secondary: "bg-surface text-text border-border hover:bg-surface-muted",
  danger: "bg-surface text-bad border-border hover:bg-bad-soft",
  ghost: "bg-transparent text-muted border-transparent hover:text-text hover:bg-surface-muted",
};

export function Button({
  variant = "primary",
  busy = false,
  className,
  children,
  disabled,
  ...props
}: ButtonHTMLAttributes<HTMLButtonElement> & { variant?: ButtonVariant; busy?: boolean }) {
  return (
    <button
      {...props}
      disabled={disabled || busy}
      aria-busy={busy || undefined}
      className={cx(
        "inline-flex min-h-10 items-center justify-center gap-2 rounded-lg border px-4 text-sm font-medium transition-colors",
        "disabled:cursor-not-allowed disabled:opacity-60",
        buttonStyles[variant],
        className,
      )}
    >
      {busy && <Spinner />}
      {children}
    </button>
  );
}

export function Card({ title, actions, children, className }: { title?: ReactNode; actions?: ReactNode; children: ReactNode; className?: string }) {
  return (
    <section className={cx("rounded-2xl border border-border bg-surface p-5 sm:p-6", className)}>
      {(title || actions) && (
        <header className="mb-4 flex flex-wrap items-center justify-between gap-3">
          {title && <h2 className="text-base font-semibold">{title}</h2>}
          {actions}
        </header>
      )}
      {children}
    </section>
  );
}

export function PageHeader({ title, description, children }: { title: string; description?: ReactNode; children?: ReactNode }) {
  return (
    <div className="mb-6 flex flex-wrap items-end justify-between gap-4">
      <div>
        <h1 className="text-2xl font-semibold tracking-tight">{title}</h1>
        {description && <p className="mt-1 max-w-2xl text-sm text-muted">{description}</p>}
      </div>
      {children}
    </div>
  );
}

const inputClass =
  "min-h-10 w-full rounded-lg border border-border bg-surface px-3 text-sm text-text placeholder:text-muted/70 aria-[invalid=true]:border-bad";

export function Field({
  label,
  hint,
  error,
  children,
}: {
  label: string;
  hint?: ReactNode;
  error?: string;
  children: (props: { id: string; "aria-describedby"?: string; "aria-invalid"?: boolean }) => ReactNode;
}) {
  const id = useId();
  const hintId = `${id}-hint`;
  const errorId = `${id}-error`;
  const describedBy = [hint && hintId, error && errorId].filter(Boolean).join(" ") || undefined;
  return (
    <div className="flex flex-col gap-1.5">
      <label htmlFor={id} className="text-sm font-medium">
        {label}
      </label>
      {children({ id, "aria-describedby": describedBy, "aria-invalid": error ? true : undefined })}
      {hint && !error && (
        <p id={hintId} className="text-xs text-muted">
          {hint}
        </p>
      )}
      {error && (
        <p id={errorId} className="text-xs text-bad">
          {error}
        </p>
      )}
    </div>
  );
}

export function Input({ className, ...props }: InputHTMLAttributes<HTMLInputElement>) {
  return <input {...props} className={cx(inputClass, className)} />;
}

export function Select({ className, ...props }: SelectHTMLAttributes<HTMLSelectElement>) {
  return <select {...props} className={cx(inputClass, "pr-8", className)} />;
}

export function Spinner({ label }: { label?: string }) {
  return (
    <span role={label ? "status" : undefined} className="inline-flex items-center gap-2">
      <span aria-hidden className="size-4 animate-spin rounded-full border-2 border-current border-t-transparent" />
      {label && <span className="text-sm text-muted">{label}</span>}
    </span>
  );
}

type Tone = "neutral" | "ok" | "warn" | "bad" | "accent";

const toneStyles: Record<Tone, string> = {
  neutral: "bg-surface-muted text-muted",
  ok: "bg-ok-soft text-ok",
  warn: "bg-warn-soft text-warn",
  bad: "bg-bad-soft text-bad",
  accent: "bg-accent-soft text-accent",
};

export function Badge({ tone = "neutral", children }: { tone?: Tone; children: ReactNode }) {
  return (
    <span className={cx("inline-flex items-center rounded-full px-2.5 py-0.5 text-xs font-medium", toneStyles[tone])}>
      {children}
    </span>
  );
}

/** Colours for every status the backend reports. */
export function StatusBadge({ status }: { status: string }) {
  const tone: Tone =
    status === "Verified" || status === "Completed"
      ? "ok"
      : status === "Rejected" || status === "Failed"
        ? "bad"
        : status === "Pending" || status === "Screening" || status === "PayoutPending"
          ? "warn"
          : "neutral";
  const label = status === "PayoutPending" ? "Payout pending" : status;
  return <Badge tone={tone}>{label}</Badge>;
}

export function Notice({ tone = "neutral", title, children }: { tone?: Tone; title?: string; children?: ReactNode }) {
  return (
    <div
      role={tone === "bad" ? "alert" : "status"}
      className={cx("rounded-lg px-4 py-3 text-sm", toneStyles[tone], tone === "neutral" && "text-text")}
    >
      {title && <p className="font-medium">{title}</p>}
      {children && <div className={cx(title && "mt-0.5", "opacity-90")}>{children}</div>}
    </div>
  );
}

/** An error from the API (problem details: title, detail, validation messages) or anything else. */
export function ErrorNotice({ error }: { error: unknown }) {
  if (!error) return null;
  if (error instanceof ApiError) {
    const { title, detail, errors } = error.problem;
    const messages = Object.values(errors ?? {}).flat();
    return (
      <Notice tone="bad" title={title ?? `Request failed (${error.status})`}>
        {detail && <p>{detail}</p>}
        {messages.length > 0 && (
          <ul className="mt-1 list-disc pl-5">
            {messages.map((message) => (
              <li key={message}>{message}</li>
            ))}
          </ul>
        )}
        {!detail && messages.length === 0 && error.status === 0 && <p>Is the service running?</p>}
      </Notice>
    );
  }
  return <Notice tone="bad" title="Something went wrong">{error instanceof Error ? error.message : String(error)}</Notice>;
}

export function Money({ minor, className }: { minor: number; className?: string }) {
  return <span className={cx("tabular-nums", className)}>{formatMoney(minor)}</span>;
}

/** A shortened id with the full value available to copy and to assistive tech. */
export function ShortId({ value }: { value: string }) {
  return (
    <code className="font-mono text-xs text-muted" title={value}>
      {value.slice(0, 8)}…
    </code>
  );
}

export function formatTime(value: string | null | undefined): string {
  if (!value) return "";
  const date = new Date(value);
  return Number.isNaN(date.getTime())
    ? value
    : date.toLocaleString(undefined, { dateStyle: "medium", timeStyle: "short" });
}
