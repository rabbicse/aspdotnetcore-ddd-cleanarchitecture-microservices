import Link from "next/link";

/**
 * The mark: one wallet, four kinds of money. A ring where four strokes meet, each in its money's colour. On a coloured
 * shell the ring is white; `onPage` draws it in the page's text colour. The same drawing is the favicon (app/icon.svg).
 */
export function InterchangeMark({ className = "size-8", onPage = false }: { className?: string; onPage?: boolean }) {
  const ring = onPage ? "var(--fg)" : "var(--shell-strong)";
  return (
    <svg viewBox="0 0 32 32" className={className} aria-hidden focusable="false">
      <g strokeLinecap="round" strokeWidth={3.6} fill="none">
        <path d="M2.5 16h6.5" stroke={onPage ? "var(--in-line)" : "var(--mark-in)"} />
        <path d="M16 2.5v6.5" stroke={onPage ? "var(--id-line)" : "var(--mark-id)"} />
        <path d="m21 11 5.3-5.3" stroke={onPage ? "var(--out-line)" : "var(--mark-out)"} />
        <path d="m21 21 5.3 5.3" stroke={onPage ? "var(--bank-line)" : "var(--mark-bank)"} />
      </g>
      <circle cx="16" cy="16" r="5.8" fill="none" stroke={ring} strokeWidth={3.4} />
    </svg>
  );
}

export function Wordmark({ compact = false }: { compact?: boolean }) {
  return (
    <Link href="/" className="inline-flex min-h-11 items-center gap-2.5 rounded-ctl text-shell-strong" aria-label="Digital Wallet, overview">
      <InterchangeMark className={compact ? "size-7" : "size-8"} />
      <span className={compact ? "text-[1.0625rem] font-bold tracking-tight" : "text-[1.1875rem] font-bold tracking-tight"}>Digital Wallet</span>
    </Link>
  );
}
