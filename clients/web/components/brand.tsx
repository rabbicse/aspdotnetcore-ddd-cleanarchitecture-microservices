import Link from "next/link";

/**
 * The interchange mark: a porcelain ring where four lines meet, one stub in each line ink, bent only at 45 and 90
 * degrees. The same drawing is the favicon (app/icon.svg).
 */
export function InterchangeMark({ className = "size-8" }: { className?: string }) {
  return (
    <svg viewBox="0 0 32 32" className={className} aria-hidden focusable="false">
      <g strokeLinecap="round" strokeWidth={3.2} fill="none">
        <path d="M2.5 16h7" stroke="var(--ink-in)" />
        <path d="M16 2.5v7" stroke="var(--porcelain)" />
        <path d="m20.8 11.2 5.7-5.7" stroke="var(--ink-out)" />
        <path d="m20.8 20.8 5.7 5.7" stroke="var(--ink-bank)" />
      </g>
      <circle cx="16" cy="16" r="6" fill="var(--midnight)" stroke="var(--porcelain)" strokeWidth={3} />
    </svg>
  );
}

export function Wordmark({ compact = false }: { compact?: boolean }) {
  return (
    <Link href="/" className="inline-flex items-center gap-3 rounded-md" aria-label="Digital Wallet, overview">
      <InterchangeMark className={compact ? "size-7" : "size-9"} />
      <span className={compact ? "signage text-[0.9rem] font-bold" : "signage text-[1.02rem] font-bold"}>Digital Wallet</span>
    </Link>
  );
}
