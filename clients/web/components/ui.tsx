"use client";

import type { ButtonHTMLAttributes, ComponentType, InputHTMLAttributes, ReactNode, SelectHTMLAttributes, SVGProps } from "react";
import { useId } from "react";
import { ApiError } from "@/lib/api/http";
import { formatMoney } from "@/lib/money";
import { AlertIcon, BankIcon, CheckIcon, ChevronDownIcon, IdentityIcon, InfoIcon, LedgerIcon, SendIcon, TopUpIcon } from "./icons";

/**
 * The building blocks, in both themes (app/globals.css, DESIGN.md). Colours come only from the named tokens; a money
 * colour comes from the area's `data-money`.
 */

export function cx(...classes: (string | false | null | undefined)[]): string {
  return classes.filter(Boolean).join(" ");
}

type ButtonVariant = "primary" | "secondary" | "danger" | "ghost";

const quietDisabled = "disabled:border-rule disabled:bg-transparent disabled:text-fg-3";
const buttonStyles: Record<ButtonVariant, string> = {
  primary: "action-fill border-transparent enabled:hover:brightness-110 disabled:bg-raised disabled:bg-none disabled:text-fg-3",
  secondary: `bg-card text-fg border-edge hover:bg-raised ${quietDisabled}`,
  danger: `bg-transparent text-alert-text border-alert hover:bg-alert-ground ${quietDisabled}`,
  ghost: `bg-transparent text-fg-2 border-transparent hover:text-fg hover:bg-raised ${quietDisabled} disabled:border-transparent`,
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
        "inline-flex min-h-11 items-center justify-center gap-2 rounded-ctl border px-5 text-[0.9375rem] font-bold transition duration-150",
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

export type Tint = "in" | "out" | "bank" | "id" | "alert" | "none";

/** The area's money colour for a saga line (lib/devbus.ts's `Line`). */
export const tintOf = (line: keyof typeof lineInk): Tint => (line === "identity" ? "id" : line === "system" ? "none" : line);

type IconType = ComponentType<SVGProps<SVGSVGElement>>;
const tintIcons: Record<Tint, IconType> = { in: TopUpIcon, out: SendIcon, bank: BankIcon, id: IdentityIcon, alert: AlertIcon, none: LedgerIcon };

/** The coloured square that says which kind of money a row, a card or a board is about. */
export function MoneyChip({ tint, icon, className }: { tint: Tint; icon?: IconType; className?: string }) {
  const Icon = icon ?? tintIcons[tint];
  return (
    <span aria-hidden data-money={tint} className={cx("m-chip grid size-10 shrink-0 place-items-center rounded-xl", className)}>
      <Icon className="size-[1.2rem]" />
    </span>
  );
}

/** A panel. `tint` gives its title a coloured chip. `data-card` marks it for the showcase screenshots. */
export function Card({
  title,
  actions,
  tint,
  icon,
  children,
  className,
}: {
  title?: ReactNode;
  actions?: ReactNode;
  tint?: Tint;
  icon?: IconType;
  children: ReactNode;
  className?: string;
}) {
  return (
    <section data-card className={cx("card-shadow @container rounded-card bg-card p-5 sm:p-6", className)}>
      {(title || actions) && (
        <header className="mb-4 flex flex-wrap items-center justify-between gap-3">
          {title && (
            <div className="flex min-w-0 items-center gap-3">
              {tint && <MoneyChip tint={tint} icon={icon} />}
              <h2 className="min-w-0 text-[1.1875rem] font-bold tracking-tight">{title}</h2>
            </div>
          )}
          {actions}
        </header>
      )}
      {children}
    </section>
  );
}

export function PageHeader({ title, description, children }: { title: string; description?: ReactNode; children?: ReactNode }) {
  return (
    <div className="mb-7 flex flex-wrap items-end justify-between gap-4">
      <div>
        <h1 className="text-balance text-[1.875rem] font-extrabold leading-tight tracking-tight sm:text-[2.25rem]">{title}</h1>
        {description && <p className="mt-1.5 max-w-[68ch] text-pretty text-base leading-relaxed text-fg-2">{description}</p>}
      </div>
      {children}
    </div>
  );
}

const inputClass = cx(
  "min-h-12 w-full rounded-ctl border border-edge bg-field px-3.5 text-base text-fg",
  "placeholder:text-fg-3 transition-colors duration-150 hover:border-fg-2",
  "focus:border-action focus-visible:outline-2 focus-visible:outline-offset-1 focus-visible:outline-action",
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
      <label htmlFor={id} className="text-[0.875rem] font-semibold text-fg">
        {label}
      </label>
      {children({ id, "aria-describedby": describedBy, "aria-invalid": error ? true : undefined })}
      {hint && !error && (
        <p id={hintId} className="text-[0.8125rem] leading-snug text-fg-3">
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
      <ChevronDownIcon className="pointer-events-none absolute right-3 top-1/2 size-4 -translate-y-1/2 text-fg-2" />
    </span>
  );
}

export function Spinner({ label }: { label?: string }) {
  return (
    <span role={label ? "status" : undefined} className="inline-flex items-center gap-2.5">
      <span aria-hidden className="size-4 animate-spin rounded-full border-2 border-current border-t-transparent opacity-80" />
      {label && <span className="text-sm text-fg-2">{label}</span>}
    </span>
  );
}

type Tone = "neutral" | "ok" | "warn" | "bad" | "accent";

/** Status badges: a coloured ground, the word, and a shape, so the state is never told by colour alone. */
const badgeStyles: Record<Tone, string> = {
  neutral: "bg-raised text-fg-2",
  ok: "bg-done-ground text-done-text",
  warn: "bg-wait-ground text-wait-text",
  bad: "bg-alert-ground text-alert-text",
  accent: "bg-raised text-fg",
};

function BadgeGlyph({ tone }: { tone: Tone }) {
  const path = tone === "ok" ? "m1 4.5 2 2 4-4.5" : tone === "bad" ? "m1.5 1.5 5 5M6.5 1.5l-5 5" : null;
  if (path)
    return (
      <svg aria-hidden viewBox="0 0 8 8" className="size-2.5" fill="none" stroke="currentColor" strokeWidth={1.6} strokeLinecap="round" strokeLinejoin="round">
        <path d={path} />
      </svg>
    );
  if (tone === "warn") return <span aria-hidden className="size-2 rounded-full border-2 border-current" />;
  return null;
}

/** `plain` is for a badge that sits on a coloured area: the card's own ground, so it stays readable there. */
export function Badge({ tone = "neutral", plain = false, children }: { tone?: Tone; plain?: boolean; children: ReactNode }) {
  return (
    <span
      className={cx(
        "inline-flex items-center gap-1.5 whitespace-nowrap rounded-full px-2.5 py-1 text-[0.8125rem] font-semibold leading-none",
        plain ? "bg-card text-fg" : badgeStyles[tone],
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
  neutral: "bg-raised text-fg",
  ok: "bg-done-ground text-done-text",
  warn: "bg-wait-ground text-wait-text",
  bad: "bg-alert-ground text-alert-text",
  accent: "bg-raised text-fg",
};

function NoticeIcon({ tone }: { tone: Tone }) {
  if (tone === "bad") return <AlertIcon className="mt-0.5 size-[1.125rem] shrink-0" />;
  if (tone === "ok") return <CheckIcon className="mt-0.5 size-[1.125rem] shrink-0" />;
  return <InfoIcon className="mt-0.5 size-[1.125rem] shrink-0" />;
}

export function Notice({ tone = "neutral", title, children }: { tone?: Tone; title?: string; children?: ReactNode }) {
  return (
    <div role={tone === "bad" ? "alert" : "status"} className={cx("flex gap-3 rounded-ctl px-4 py-3 text-[0.9375rem]", noticeStyles[tone])}>
      <NoticeIcon tone={tone} />
      <div className="min-w-0 flex-1">
        {title && <p className="font-bold">{title}</p>}
        {children && <div className={cx(title && "mt-0.5", "leading-relaxed")}>{children}</div>}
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
    <code className={cx("font-mono text-[0.75rem] text-fg-3", className)} title={value}>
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

/** The stroke of a line, for saga lines, the network map and the journal. */
export const lineInk = {
  identity: "var(--id-line)",
  in: "var(--in-line)",
  out: "var(--out-line)",
  bank: "var(--bank-line)",
  system: "var(--edge)",
} as const;

/** A short stroke in a line's colour, where a chip would be too much (the journal, a board's small print). */
export function LineChip({ line, className }: { line: keyof typeof lineInk; className?: string }) {
  return <span aria-hidden className={cx("inline-block h-1.5 w-5 shrink-0 rounded-full", className)} style={{ background: lineInk[line] }} />;
}
