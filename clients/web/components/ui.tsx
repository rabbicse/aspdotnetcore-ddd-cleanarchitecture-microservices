"use client";

import type { ButtonHTMLAttributes, InputHTMLAttributes, ReactNode, SelectHTMLAttributes } from "react";
import { useId } from "react";
import { ApiError } from "@/lib/api/http";
import { formatMoney } from "@/lib/money";
import { AlertIcon, CheckIcon, ChevronDownIcon, InfoIcon } from "./icons";

/**
 * The building blocks of the Midnight Transit world (app/globals.css). Porcelain is the only action colour; the line
 * inks belong to money movements; scarlet only to alerts.
 */

export function cx(...classes: (string | false | null | undefined)[]): string {
  return classes.filter(Boolean).join(" ");
}

type ButtonVariant = "primary" | "secondary" | "danger" | "ghost";

// Disabled: the primary stays a porcelain fill, dimmed, so the main action still reads as the main action at rest;
// the outlined variants fade to the quiet rule.
const quietDisabled = "disabled:border-porcelain-4 disabled:bg-transparent disabled:text-porcelain-3";
const buttonStyles: Record<ButtonVariant, string> = {
  primary:
    "bg-porcelain text-midnight border-porcelain hover:bg-porcelain-2 hover:border-porcelain-2 disabled:opacity-45 disabled:hover:bg-porcelain disabled:hover:border-porcelain",
  secondary: `bg-transparent text-porcelain border-porcelain-3 hover:border-porcelain hover:bg-panel-raised ${quietDisabled}`,
  danger: `bg-transparent text-alert-text border-alert/70 hover:border-alert hover:bg-alert-ground ${quietDisabled}`,
  ghost: `bg-transparent text-porcelain-2 border-transparent hover:text-porcelain hover:bg-panel-raised ${quietDisabled} disabled:border-transparent`,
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
        "signage inline-flex min-h-10 items-center justify-center gap-2 rounded-md border px-4 text-[0.8125rem] font-bold transition-colors duration-150",
        "disabled:cursor-not-allowed",
        buttonStyles[variant],
        className,
      )}
    >
      {busy && <Spinner />}
      {children}
    </button>
  );
}

/** A panel on the midnight ground. `data-card` marks it for the showcase screenshots. */
export function Card({
  title,
  actions,
  children,
  className,
}: {
  title?: ReactNode;
  actions?: ReactNode;
  children: ReactNode;
  className?: string;
}) {
  return (
    <section data-card className={cx("rounded-xl border border-rule bg-panel p-5 sm:p-6", className)}>
      {(title || actions) && (
        <header className="mb-5 flex flex-wrap items-center justify-between gap-3 border-b border-rule pb-4">
          {title && <h2 className="signage text-sm font-bold">{title}</h2>}
          {actions}
        </header>
      )}
      {children}
    </section>
  );
}

export function PageHeader({ title, description, children }: { title: string; description?: ReactNode; children?: ReactNode }) {
  return (
    <div className="mb-8 flex flex-wrap items-end justify-between gap-4">
      <div>
        <h1 className="text-balance text-[2rem] font-extrabold leading-tight tracking-tight sm:text-[2.5rem]">{title}</h1>
        {description && <p className="mt-2 max-w-[68ch] text-pretty text-[0.95rem] leading-relaxed text-porcelain-2">{description}</p>}
      </div>
      {children}
    </div>
  );
}

const inputClass = cx(
  "min-h-11 w-full rounded-md border border-porcelain-4 bg-midnight px-3 text-[0.95rem] text-porcelain",
  "placeholder:text-porcelain-3 transition-colors duration-150 hover:border-porcelain-3",
  "focus:border-porcelain focus-visible:outline-2 focus-visible:outline-offset-1 focus-visible:outline-porcelain",
  "aria-[invalid=true]:border-alert disabled:opacity-60",
);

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
    <div className="flex flex-col gap-2">
      <label htmlFor={id} className="text-[0.875rem] font-semibold text-porcelain">
        {label}
      </label>
      {children({ id, "aria-describedby": describedBy, "aria-invalid": error ? true : undefined })}
      {hint && !error && (
        <p id={hintId} className="text-[0.8125rem] leading-snug text-porcelain-3">
          {hint}
        </p>
      )}
      {error && (
        <p id={errorId} className="flex items-start gap-1.5 text-[0.8125rem] leading-snug text-alert-text">
          <AlertIcon className="mt-px size-4 shrink-0" />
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
  return (
    <span className={cx("relative flex", className)}>
      <select {...props} className={cx(inputClass, "cursor-pointer appearance-none pr-10")} />
      <ChevronDownIcon className="pointer-events-none absolute right-3 top-1/2 size-4 -translate-y-1/2 text-porcelain-2" />
    </span>
  );
}

export function Spinner({ label }: { label?: string }) {
  return (
    <span role={label ? "status" : undefined} className="inline-flex items-center gap-2.5">
      <span aria-hidden className="size-4 animate-spin rounded-full border-2 border-current border-t-transparent opacity-80" />
      {label && <span className="text-sm text-porcelain-2">{label}</span>}
    </span>
  );
}

type Tone = "neutral" | "ok" | "warn" | "bad" | "accent";

/**
 * Status badges speak the departures board's language, in text and shape, never in colour alone: arrived is a solid
 * porcelain rim with a filled dot, in transit a dashed rim with a hollow ring, suspended scarlet with a cross.
 */
const badgeStyles: Record<Tone, string> = {
  neutral: "border-rule-strong text-porcelain-2",
  ok: "border-porcelain/80 text-porcelain",
  warn: "border-dashed border-porcelain-3 text-porcelain-2",
  bad: "border-alert bg-alert-ground text-alert-text",
  accent: "border-ink-bank text-porcelain",
};

function BadgeGlyph({ tone }: { tone: Tone }) {
  if (tone === "ok") return <span aria-hidden className="size-1.5 rounded-full bg-porcelain" />;
  if (tone === "warn") return <span aria-hidden className="size-2 rounded-full border border-porcelain-2" />;
  if (tone === "bad")
    return (
      <svg aria-hidden viewBox="0 0 8 8" className="size-2" stroke="currentColor" strokeWidth={1.6} strokeLinecap="round">
        <path d="m1 1 6 6M7 1 1 7" />
      </svg>
    );
  return null;
}

export function Badge({ tone = "neutral", children }: { tone?: Tone; children: ReactNode }) {
  return (
    <span
      className={cx(
        "inline-flex items-center gap-1.5 whitespace-nowrap rounded-full border px-2.5 py-0.5 text-[0.75rem] font-semibold",
        badgeStyles[tone],
      )}
    >
      <BadgeGlyph tone={tone} />
      {children}
    </span>
  );
}

export function statusTone(status: string): Tone {
  if (status === "Verified" || status === "Completed") return "ok";
  if (status === "Rejected" || status === "Failed" || status === "Declined") return "bad";
  if (status === "Pending" || status === "Screening" || status === "Settling" || status === "PayoutPending") return "warn";
  return "neutral";
}

/** Badges for every status the backend reports. */
export function StatusBadge({ status }: { status: string }) {
  const label = status === "PayoutPending" ? "Payout pending" : status;
  return <Badge tone={statusTone(status)}>{label}</Badge>;
}

const noticeStyles: Record<Tone, string> = {
  neutral: "border-rule bg-panel-raised text-porcelain",
  ok: "border-porcelain/60 bg-panel-raised text-porcelain",
  warn: "border-dashed border-porcelain-3 bg-panel-raised text-porcelain",
  bad: "border-alert bg-alert-ground text-porcelain",
  accent: "border-ink-bank bg-panel-raised text-porcelain",
};

function NoticeIcon({ tone }: { tone: Tone }) {
  if (tone === "bad") return <AlertIcon className="mt-0.5 size-[1.125rem] shrink-0 text-alert-text" />;
  if (tone === "ok") return <CheckIcon className="mt-0.5 size-[1.125rem] shrink-0" />;
  return <InfoIcon className="mt-0.5 size-[1.125rem] shrink-0 text-porcelain-2" />;
}

export function Notice({ tone = "neutral", title, children }: { tone?: Tone; title?: string; children?: ReactNode }) {
  return (
    <div role={tone === "bad" ? "alert" : "status"} className={cx("flex gap-3 rounded-lg border px-4 py-3 text-sm", noticeStyles[tone])}>
      <NoticeIcon tone={tone} />
      <div className="min-w-0 flex-1">
        {title && <p className={cx("font-bold", tone === "bad" && "text-alert-text")}>{title}</p>}
        {children && <div className={cx(title && "mt-0.5", "leading-relaxed text-porcelain-2")}>{children}</div>}
      </div>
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
  return (
    <Notice tone="bad" title="Something went wrong">
      {error instanceof Error ? error.message : String(error)}
    </Notice>
  );
}

export function Money({ minor, className }: { minor: number; className?: string }) {
  return <span className={cx("tabular-nums", className)}>{formatMoney(minor)}</span>;
}

/** A shortened id with the full value available on hover and to assistive tech. */
/**
 * An id in short: its last six characters. Wallet ids are time-ordered (their prefix is the creation time), so the
 * tail is what tells two apart. The whole id is in the title and is what a screen reader reads.
 */
export function ShortId({ value, className }: { value: string; className?: string }) {
  return (
    <code className={cx("font-mono text-[0.75rem] text-porcelain-3", className)} title={value}>
      <span aria-hidden="true">…{value.slice(-6)}</span>
      <span className="sr-only">id {value}</span>
    </code>
  );
}

export function formatTime(value: string | null | undefined): string {
  if (!value) return "";
  const date = new Date(value);
  return Number.isNaN(date.getTime()) ? value : date.toLocaleString(undefined, { dateStyle: "medium", timeStyle: "short" });
}

/** "14:02" for the departures board; the full date in the title. */
export function formatClock(value: string | null | undefined): string {
  if (!value) return "";
  const date = new Date(value);
  return Number.isNaN(date.getTime()) ? value : date.toLocaleTimeString(undefined, { hour: "2-digit", minute: "2-digit" });
}

/** The ink of a line, for chips, tracks and the journal. */
export const lineInk = {
  identity: "var(--porcelain)",
  in: "var(--ink-in)",
  out: "var(--ink-out)",
  bank: "var(--ink-bank)",
  system: "var(--porcelain-4)",
} as const;

/** A short horizontal stroke in a line's ink: the line's chip on the departures board and in the journal. */
export function LineChip({ line, className }: { line: keyof typeof lineInk; className?: string }) {
  return <span aria-hidden className={cx("inline-block h-1 w-5 shrink-0 rounded-full", className)} style={{ background: lineInk[line] }} />;
}
