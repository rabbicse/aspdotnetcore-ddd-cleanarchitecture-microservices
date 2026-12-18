"use client";

import { useRouter } from "next/navigation";
import { useState, type MouseEvent } from "react";
import type { Line } from "@/lib/devbus";
import { lineInk } from "./ui";

/**
 * The network: the six core cases as metro lines meeting at the wallet. Drawn by hand on a 1080 x 420 grid; lines
 * bend only at 45 and 90 degrees. Identity comes in from the left (Onboarding, with KYC rejected branching off at
 * Screening), Top up comes down from the card, Transfer and Withdrawal leave to the right, and Failure &
 * compensation loops the held money back from both into the wallet. Each case's plate links to its screen; hovering
 * or focusing a case brings its line forward. "You are here" marks the customer's place on the identity line.
 */

export type CaseId = "onboarding" | "rejected" | "top-up" | "transfer" | "withdrawal" | "failure";
export type Position = "register" | "screening" | "verified" | "rejected" | "wallet";

interface Case {
  id: CaseId;
  name: string;
  href: string;
  line: Line | "alert";
}

export const cases: Case[] = [
  { id: "onboarding", name: "Onboarding", href: "/onboarding", line: "identity" },
  { id: "rejected", name: "KYC rejected", href: "/onboarding", line: "alert" },
  { id: "top-up", name: "Top up", href: "/wallet", line: "in" },
  { id: "transfer", name: "Transfer", href: "/wallet", line: "out" },
  { id: "withdrawal", name: "Withdrawal", href: "/wallet", line: "bank" },
  { id: "failure", name: "Failure & compensation", href: "/wallet", line: "alert" },
];

export const caseInk = (line: Case["line"]) => (line === "alert" ? "var(--alert)" : lineInk[line]);

const W = { x: 540, y: 250 }; // the wallet interchange

const positions: Record<Position, { x: number; y: number }> = {
  register: { x: 80, y: 250 },
  screening: { x: 240, y: 250 },
  verified: { x: 400, y: 250 },
  rejected: { x: 420, y: 330 },
  wallet: W,
};

export function NetworkMap({ here }: { here: Position | null }) {
  const router = useRouter();
  const [active, setActive] = useState<CaseId | null>(null);
  const dim = (id: CaseId) => (active !== null && active !== id ? 0.22 : 1);

  // Client-side navigation for the plates (plain SVG links would reload the page).
  const go = (href: string) => (event: MouseEvent) => {
    if (event.metaKey || event.ctrlKey || event.shiftKey) return;
    event.preventDefault();
    router.push(href);
  };

  const plate = (id: CaseId, x: number, y: number, anchor: "start" | "middle" | "end", lines: string[] = [cases.find((c) => c.id === id)!.name]) => {
    const item = cases.find((c) => c.id === id)!;
    return (
      <a
        href={item.href}
        onClick={go(item.href)}
        onMouseEnter={() => setActive(id)}
        onMouseLeave={() => setActive(null)}
        onFocus={() => setActive(id)}
        onBlur={() => setActive(null)}
        aria-label={`${item.name}: open ${item.href === "/wallet" ? "the wallet" : "onboarding"}`}
        className="map-plate"
      >
        <text x={x} y={y} textAnchor={anchor} className="fill-porcelain text-[17px] font-extrabold uppercase tracking-[0.08em]" style={{ opacity: dim(id) }}>
          {lines.map((text, index) => (
            <tspan key={text} x={x} dy={index === 0 ? 0 : 20}>
              {text}
            </tspan>
          ))}
        </text>
      </a>
    );
  };

  const label = (text: string, x: number, y: number, anchor: "start" | "middle" | "end" = "middle", opacity = 1) => (
    <text x={x} y={y} textAnchor={anchor} className="fill-porcelain-2 text-[11.5px] font-bold uppercase tracking-[0.1em]" style={{ opacity }}>
      {text}
    </text>
  );

  const station = (x: number, y: number, opacity = 1, ink = "var(--midnight)") => (
    <circle cx={x} cy={y} r={7} fill="var(--porcelain)" stroke={ink} strokeWidth={3.5} style={{ opacity }} />
  );

  const terminus = (x: number, y: number, opacity = 1, stroke = "var(--porcelain)") => (
    <circle cx={x} cy={y} r={10} fill="var(--midnight)" stroke={stroke} strokeWidth={4.5} style={{ opacity }} />
  );

  const line = { fill: "none", strokeWidth: 8, strokeLinecap: "round" as const, strokeLinejoin: "round" as const };
  const pos = here ? positions[here] : null;

  return (
    <svg viewBox="0 0 1080 420" className="block h-auto w-full min-w-[46rem]" role="group" aria-label="Network map of the six wallet cases">
      <style>{`.map-plate { cursor: pointer; outline: none; } .map-plate:focus-visible text { text-decoration: underline; text-decoration-thickness: 2px; text-underline-offset: 5px; }`}</style>

      {/* A faint street grid under the network: enamel texture, nothing to read. */}
      <g aria-hidden stroke="var(--rule)" strokeWidth={1}>
        {Array.from({ length: 12 }, (_, i) => (
          <path key={`v${i}`} d={`M${60 + i * 90} 20V400`} />
        ))}
        {Array.from({ length: 5 }, (_, i) => (
          <path key={`h${i}`} d={`M20 ${50 + i * 80}H1060`} />
        ))}
      </g>

      <g aria-hidden>
        {/* Failure & compensation: from Screening and Paying out, the hold comes back to the wallet. */}
        <g style={{ opacity: dim("failure") }} stroke="var(--alert)" {...line} strokeWidth={5} strokeDasharray="2 12">
          <path d="M820 170L900 250L820 330" />
          <path d={`M900 250H${W.x + 22}`} />
        </g>
        {/* KYC rejected: off the identity line at Screening. */}
        <path d="M240 250L320 330H420" stroke="var(--alert)" {...line} strokeWidth={5} strokeDasharray="2 12" style={{ opacity: dim("rejected") }} />
        {/* Onboarding: the identity line, porcelain. */}
        <path d={`M80 250H${W.x}`} stroke={lineInk.identity} {...line} style={{ opacity: dim("onboarding") }} />
        {/* Top up: down from the card into the wallet. */}
        <path d={`M${W.x} 80V${W.y}`} stroke={lineInk.in} {...line} style={{ opacity: dim("top-up") }} />
        {/* Transfer: out to the right and up. */}
        <path d={`M${W.x} ${W.y}L620 170H980`} stroke={lineInk.out} {...line} style={{ opacity: dim("transfer") }} />
        {/* Withdrawal: out to the right and down, to the bank. */}
        <path d={`M${W.x} ${W.y}L620 330H980`} stroke={lineInk.bank} {...line} style={{ opacity: dim("withdrawal") }} />

        {/* Stations, named after the backend's states. */}
        {station(240, 250, dim("onboarding"))}
        {station(400, 250, dim("onboarding"))}
        {terminus(80, 250, dim("onboarding"))}
        {label("Registered", 80, 226, "middle", dim("onboarding"))}
        {label("Screening", 240, 226, "middle", dim("onboarding"))}
        {label("Verified", 400, 226, "middle", dim("onboarding"))}
        {terminus(420, 330, dim("rejected"), "var(--alert)")}

        {terminus(W.x, 80, dim("top-up"))}
        {station(W.x, 165, dim("top-up"))}
        {label("Requested", W.x + 22, 84, "start", dim("top-up"))}
        {label("Charging", W.x + 22, 169, "start", dim("top-up"))}

        {station(720, 170, dim("transfer"))}
        {station(820, 170, dim("transfer"))}
        {terminus(980, 170, dim("transfer"))}
        {label("Held", 720, 148, "middle", dim("transfer"))}
        {label("Screening", 820, 148, "middle", dim("transfer"))}
        {label("Posted", 980, 148, "middle", dim("transfer"))}

        {station(720, 330, dim("withdrawal"))}
        {station(820, 330, dim("withdrawal"))}
        {terminus(980, 330, dim("withdrawal"))}
        {label("Held", 720, 360, "middle", dim("withdrawal"))}
        {label("Paying out", 820, 360, "middle", dim("withdrawal"))}
        {label("Paid", 980, 360, "middle", dim("withdrawal"))}

        <circle cx={900} cy={250} r={9} fill="var(--midnight)" stroke="var(--alert)" strokeWidth={3.5} strokeDasharray="4 3" style={{ opacity: dim("failure") }} />
        {label("Released", 900, 282, "middle", dim("failure"))}

        {/* The wallet: the interchange every line meets at. */}
        <circle cx={W.x} cy={W.y} r={20} fill="var(--midnight)" stroke="var(--porcelain)" strokeWidth={6} />
        <text x={W.x} y={W.y + 48} textAnchor="middle" className="fill-porcelain text-[13px] font-extrabold uppercase tracking-[0.12em]">
          Wallet
        </text>
      </g>

      {/* You are here. */}
      {pos && (
        <g aria-hidden>
          <circle cx={pos.x} cy={pos.y} r={here === "wallet" ? 30 : 18} fill="none" stroke="var(--porcelain)" strokeWidth={2} className="map-here" />
          <circle cx={pos.x} cy={pos.y} r={here === "wallet" ? 30 : 18} fill="none" stroke="var(--porcelain)" strokeWidth={1.5} />
        </g>
      )}

      {/* The six cases: each plate is a link to its screen. */}
      {plate("onboarding", 60, 196, "start")}
      {plate("rejected", 444, 336, "start")}
      {plate("top-up", W.x - 22, 86, "end")}
      {plate("transfer", 1000, 118, "end")}
      {plate("withdrawal", 1000, 396, "end")}
      {plate("failure", 924, 244, "start", ["Failure &", "compensation"])}
    </svg>
  );
}
