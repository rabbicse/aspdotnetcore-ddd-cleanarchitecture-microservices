"use client";

import { useRouter } from "next/navigation";
import { useState, type MouseEvent } from "react";
import type { Line } from "@/lib/devbus";
import { lineInk } from "./ui";

/**
 * The network: the six core cases as metro lines meeting at the wallet. Drawn by hand, wide on a 1080 x 420 grid and,
 * for phones, tall on a 360 x 760 one; lines bend only at 45 and 90 degrees. Identity comes in from the left (Onboarding, with KYC rejected branching off at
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

interface Point {
  x: number;
  y: number;
}

/** Where the "you are here" ring sits on each layout. */
const wideAt: Record<Position, Point> = {
  register: { x: 80, y: 250 },
  screening: { x: 240, y: 250 },
  verified: { x: 400, y: 250 },
  rejected: { x: 420, y: 330 },
  wallet: { x: 540, y: 250 },
};

const tallAt: Record<Position, Point> = {
  register: { x: 180, y: 70 },
  screening: { x: 180, y: 150 },
  verified: { x: 180, y: 230 },
  rejected: { x: 270, y: 200 },
  wallet: { x: 180, y: 330 },
};

type Anchor = "start" | "middle" | "end";

/** The drawing kit both layouts share: plates (links), station names, stations, termini and line strokes. */
function useKit(plateSize: number, labelSize: number) {
  const router = useRouter();
  const [active, setActive] = useState<CaseId | null>(null);
  const dim = (id: CaseId) => (active !== null && active !== id ? 0.22 : 1);

  // Client-side navigation for the plates (plain SVG links would reload the page).
  const go = (href: string) => (event: MouseEvent) => {
    if (event.metaKey || event.ctrlKey || event.shiftKey) return;
    event.preventDefault();
    router.push(href);
  };

  const plate = (id: CaseId, x: number, y: number, anchor: Anchor, lines: string[] = [cases.find((c) => c.id === id)!.name]) => {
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
        <text x={x} y={y} textAnchor={anchor} className="fill-porcelain font-extrabold uppercase tracking-[0.08em]" style={{ opacity: dim(id), fontSize: plateSize }}>
          {lines.map((text, index) => (
            <tspan key={text} x={x} dy={index === 0 ? 0 : plateSize + 3}>
              {text}
            </tspan>
          ))}
        </text>
      </a>
    );
  };

  const label = (text: string, x: number, y: number, anchor: Anchor = "middle", opacity = 1) => (
    <text x={x} y={y} textAnchor={anchor} className="fill-porcelain-2 font-bold uppercase tracking-[0.1em]" style={{ opacity, fontSize: labelSize }}>
      {text}
    </text>
  );

  const station = (x: number, y: number, opacity = 1, ink = "var(--midnight)") => (
    <circle cx={x} cy={y} r={7} fill="var(--porcelain)" stroke={ink} strokeWidth={3.5} style={{ opacity }} />
  );

  const terminus = (x: number, y: number, opacity = 1, stroke = "var(--porcelain)") => (
    <circle cx={x} cy={y} r={10} fill="var(--midnight)" stroke={stroke} strokeWidth={4.5} style={{ opacity }} />
  );

  const released = (x: number, y: number, opacity = 1) => (
    <circle cx={x} cy={y} r={9} fill="var(--midnight)" stroke="var(--alert)" strokeWidth={3.5} strokeDasharray="4 3" style={{ opacity }} />
  );

  const interchange = (at: Point) => <circle cx={at.x} cy={at.y} r={20} fill="var(--midnight)" stroke="var(--porcelain)" strokeWidth={6} />;

  const here = (at: Point | null, big: boolean) =>
    at && (
      <g aria-hidden>
        <circle cx={at.x} cy={at.y} r={big ? 30 : 18} fill="none" stroke="var(--porcelain)" strokeWidth={2} className="map-here" />
        <circle cx={at.x} cy={at.y} r={big ? 30 : 18} fill="none" stroke="var(--porcelain)" strokeWidth={1.5} />
      </g>
    );

  const line = { fill: "none", strokeWidth: 8, strokeLinecap: "round" as const, strokeLinejoin: "round" as const };
  const dashed = { ...line, stroke: "var(--alert)", strokeWidth: 5, strokeDasharray: "2 12" };
  return { dim, plate, label, station, terminus, released, interchange, here, line, dashed };
}

const plateStyle = `.map-plate { cursor: pointer; outline: none; } .map-plate:focus-visible text { text-decoration: underline; text-decoration-thickness: 2px; text-underline-offset: 5px; }`;

/** The wide map, from the sm breakpoint up: identity from the left, the money lines to the right. */
export function NetworkMap({ here }: { here: Position | null }) {
  const { dim, plate, label, station, terminus, released, interchange, here: ring, line, dashed } = useKit(17, 11.5);
  const W = wideAt.wallet;

  return (
    <svg viewBox="0 0 1080 420" className="block h-auto w-full" role="group" aria-label="Network map of the six wallet cases">
      <style>{plateStyle}</style>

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
        <g style={{ opacity: dim("failure") }} {...dashed}>
          <path d="M820 170L900 250L820 330" />
          <path d={`M900 250H${W.x + 22}`} />
        </g>
        {/* KYC rejected: off the identity line at Screening. */}
        <path d="M240 250L320 330H420" {...dashed} style={{ opacity: dim("rejected") }} />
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
        {label("Charging", W.x - 20, 169, "end", dim("top-up"))}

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

        {released(900, 250, dim("failure"))}
        {label("Released", 926, 292, "start", dim("failure"))}

        {/* The wallet: the interchange every line meets at. */}
        {interchange(W)}
        <text x={W.x} y={W.y + 48} textAnchor="middle" className="fill-porcelain text-[13px] font-extrabold uppercase tracking-[0.12em]">
          Wallet
        </text>
      </g>

      {ring(here ? wideAt[here] : null, here === "wallet")}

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

/**
 * The tall map, for phones: identity runs top to bottom into the wallet, Top up comes in from the right, Transfer
 * and Withdrawal leave below at 45 degrees, and Failure & compensation climbs straight back up between them.
 */
export function NetworkMapTall({ here }: { here: Position | null }) {
  const { dim, plate, label, station, terminus, released, interchange, here: ring, line, dashed } = useKit(15, 10.5);
  const W = tallAt.wallet;

  return (
    <svg viewBox="0 0 360 760" className="mx-auto block h-auto w-full max-w-[26rem]" role="group" aria-label="Network map of the six wallet cases">
      <style>{plateStyle}</style>

      <g aria-hidden stroke="var(--rule)" strokeWidth={1}>
        {Array.from({ length: 5 }, (_, i) => (
          <path key={`v${i}`} d={`M${20 + i * 80} 10V750`} />
        ))}
        {Array.from({ length: 10 }, (_, i) => (
          <path key={`h${i}`} d={`M10 ${30 + i * 80}H350`} />
        ))}
      </g>

      <g aria-hidden>
        {/* Failure & compensation: from Screening and Paying out down to Released, then straight back up into the wallet. */}
        <g style={{ opacity: dim("failure") }} {...dashed}>
          <path d="M100 520L180 600L260 520" />
          <path d={`M180 600V${W.y + 22}`} />
        </g>
        {/* KYC rejected: off the identity line at Screening. */}
        <path d="M180 150L230 200H270" {...dashed} style={{ opacity: dim("rejected") }} />
        {/* Onboarding: the identity line, porcelain, down into the wallet. */}
        <path d={`M180 70V${W.y}`} stroke={lineInk.identity} {...line} style={{ opacity: dim("onboarding") }} />
        {/* Top up: in from the card on the right. */}
        <path d={`M330 ${W.y}H${W.x}`} stroke={lineInk.in} {...line} style={{ opacity: dim("top-up") }} />
        {/* Transfer: down and to the left. */}
        <path d={`M${W.x} ${W.y}L100 410V620`} stroke={lineInk.out} {...line} style={{ opacity: dim("transfer") }} />
        {/* Withdrawal: down and to the right, to the bank. */}
        <path d={`M${W.x} ${W.y}L260 410V620`} stroke={lineInk.bank} {...line} style={{ opacity: dim("withdrawal") }} />

        {terminus(180, 70, dim("onboarding"))}
        {station(180, 150, dim("onboarding"))}
        {station(180, 230, dim("onboarding"))}
        {label("Registered", 160, 74, "end", dim("onboarding"))}
        {label("Screening", 160, 154, "end", dim("onboarding"))}
        {label("Verified", 160, 234, "end", dim("onboarding"))}
        {terminus(270, 200, dim("rejected"), "var(--alert)")}

        {terminus(330, W.y, dim("top-up"))}
        {station(250, W.y, dim("top-up"))}
        {label("Requested", 340, W.y + 30, "end", dim("top-up"))}
        {label("Charging", 250, W.y - 20, "middle", dim("top-up"))}

        {station(100, 450, dim("transfer"))}
        {station(100, 520, dim("transfer"))}
        {terminus(100, 620, dim("transfer"))}
        {label("Held", 82, 454, "end", dim("transfer"))}
        {label("Screening", 82, 524, "end", dim("transfer"))}
        {label("Posted", 82, 624, "end", dim("transfer"))}

        {station(260, 450, dim("withdrawal"))}
        {station(260, 520, dim("withdrawal"))}
        {terminus(260, 620, dim("withdrawal"))}
        {label("Held", 278, 454, "start", dim("withdrawal"))}
        {label("Paying out", 278, 524, "start", dim("withdrawal"))}
        {label("Paid", 278, 624, "start", dim("withdrawal"))}

        {released(180, 600, dim("failure"))}
        {label("Released", 180, 632, "middle", dim("failure"))}

        {interchange(W)}
        <text x={W.x - 34} y={W.y + 5} textAnchor="end" className="fill-porcelain text-[12px] font-extrabold uppercase tracking-[0.12em]">
          Wallet
        </text>
      </g>

      {ring(here ? tallAt[here] : null, here === "wallet")}

      {plate("onboarding", 180, 38, "middle")}
      {plate("rejected", 270, 236, "middle")}
      {plate("top-up", 340, 292, "end")}
      {plate("transfer", 100, 664, "middle")}
      {plate("withdrawal", 260, 664, "middle")}
      {plate("failure", 180, 712, "middle", ["Failure &", "compensation"])}
    </svg>
  );
}
