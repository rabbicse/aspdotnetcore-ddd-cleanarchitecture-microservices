"use client";

import Link from "next/link";
import { usePathname, useRouter } from "next/navigation";
import type { ComponentType, ReactNode, SVGProps } from "react";
import { useBacktickToggle, useDevBus, useDevPanel, useLocalTime } from "@/lib/client/dev-panel-state";
import { isOperator, useIdentity } from "@/lib/client/identity";
import { InterchangeMark, Wordmark } from "./brand";
import { DevPanel } from "./dev-panel";
import { IdentityIcon, InboxIcon, MapIcon, OperatorIcon, ShieldIcon, SignOutIcon, TerminalIcon, WalletIcon } from "./icons";
import { Button, Select, cx } from "./ui";

/**
 * The frame of every page: the station rail on the left (wide screens) or a top bar and a bottom tab bar (narrow
 * ones), the banner with who you are acting as, and the developer panel docked on the right.
 */

type Visibility = "always" | "operator" | "signed-in";

const links: { href: string; label: string; show: Visibility; icon: ComponentType<SVGProps<SVGSVGElement>> }[] = [
  { href: "/", label: "Overview", show: "always", icon: MapIcon },
  { href: "/onboarding", label: "Onboarding", show: "always", icon: IdentityIcon },
  { href: "/wallet", label: "Wallet", show: "always", icon: WalletIcon },
  { href: "/notifications", label: "Notifications", show: "always", icon: InboxIcon },
  // With Chabi, only for users with KYC's operator permissions (kyc:read or kyc:review); always with auth off.
  { href: "/operator", label: "Operator", show: "operator", icon: OperatorIcon },
  // Chabi only: MFA, security keys, passkeys, password, sessions.
  { href: "/security", label: "Security", show: "signed-in", icon: ShieldIcon },
];

function useLinks() {
  const pathname = usePathname();
  const identity = useIdentity();
  const visible = links.filter(
    (link) =>
      link.show === "always" ||
      (link.show === "operator" && isOperator(identity)) ||
      (link.show === "signed-in" && identity.mode === "chabi" && identity.user !== null),
  );
  const isActive = (href: string) => (href === "/" ? pathname === "/" : pathname.startsWith(href));
  return { visible, isActive };
}

export function AppShell({ children }: { children: ReactNode }) {
  const panel = useDevPanel();
  useBacktickToggle(panel.toggle);

  return (
    <div className="flex min-h-screen">
      <StationRail />
      <div className="flex min-w-0 flex-1 flex-col pb-20 lg:pb-0">
        <TopBar devOpen={panel.open} onToggleDev={panel.toggle} />
        <main id="main" className="@container mx-auto w-full max-w-[84rem] flex-1 px-4 py-8 sm:px-8 lg:py-10">
          {children}
        </main>
        <footer className="mx-auto w-full max-w-[84rem] px-4 pb-8 text-[0.8125rem] text-porcelain-3 sm:px-8">
          A showcase client: amounts are demo money in BDT; nothing here moves real funds.
        </footer>
      </div>
      {panel.open && <DevPanel onClose={panel.close} />}
      <BottomTabs />
    </div>
  );
}

/** The rail: the wordmark, the stations (pages) on one vertical line, and the service status at the bottom. */
function StationRail() {
  const { visible, isActive } = useLinks();
  return (
    <div className="hidden w-[15.5rem] shrink-0 border-r border-rule bg-panel lg:block">
    <div className="sticky top-0 flex h-screen flex-col">
      <div className="px-6 pb-6 pt-7">
        <Wordmark />
      </div>
      <nav aria-label="Main" className="relative flex-1 border-t border-rule px-4 pt-6">
        <div className="relative">
        {/* The rail's own line, through every station. */}
        <span aria-hidden className="pointer-events-none absolute bottom-5 left-[calc(1.25rem-1px)] top-5 w-0.5 bg-porcelain-4" />
        <ul className="relative grid gap-1">
          {visible.map((link) => {
            const active = isActive(link.href);
            const Icon = link.icon;
            return (
              <li key={link.href}>
                <Link
                  href={link.href}
                  aria-current={active ? "page" : undefined}
                  className={cx(
                    "group relative flex min-h-11 items-center gap-3.5 rounded-md pl-2 pr-3 transition-colors duration-150",
                    active ? "bg-panel-raised text-porcelain" : "text-porcelain-2 hover:bg-panel-raised hover:text-porcelain",
                  )}
                >
                  <span className="relative z-10 grid w-6 place-items-center">
                    <span
                      aria-hidden
                      className={cx(
                        "rounded-full transition-all duration-200",
                        active ? "size-4 border-[3px] border-porcelain bg-midnight" : "size-2.5 border-2 border-porcelain-3 bg-panel group-hover:border-porcelain",
                      )}
                    />
                  </span>
                  <Icon className="size-[1.15rem] shrink-0 opacity-80" />
                  <span className="signage text-[0.8125rem] font-bold">{link.label}</span>
                </Link>
              </li>
            );
          })}
        </ul>
        </div>
      </nav>
      <ServiceStatus />
    </div>
    </div>
  );
}

/** Realtime Live (the wallet's socket is open) or Polling, and the local time. */
function ServiceStatus({ compact = false }: { compact?: boolean }) {
  const { realtime } = useDevBus();
  const time = useLocalTime();
  const live = realtime === "live";
  if (compact) {
    return (
      <span className="inline-flex items-center gap-2 text-[0.75rem] font-semibold text-porcelain-2">
        <span aria-hidden className={cx("size-2 rounded-full", live ? "bg-ink-in" : "border border-porcelain-3")} />
        {live ? "Live" : "Polling"}
      </span>
    );
  }
  return (
    <div className="border-t border-rule px-6 py-5">
      <h2 className="signage text-[0.6875rem] font-bold text-porcelain-3">Service status</h2>
      <p className="mt-2 flex items-center gap-2 text-sm font-semibold" aria-live="polite">
        <span aria-hidden className={cx("size-2.5 rounded-full", live ? "bg-ink-in" : "border-2 border-porcelain-3")} />
        {live ? "Live" : "Polling"}
      </p>
      <p className="mt-0.5 text-[0.8125rem] leading-snug text-porcelain-3">
        {live ? "Realtime pushes over the gateway" : "Pages re-read on a timer"}
      </p>
      <p className="mt-4 text-[1.75rem] font-bold leading-none tabular-nums">{time}</p>
      <p className="signage mt-1.5 text-[0.6875rem] font-bold text-porcelain-3">Local time</p>
    </div>
  );
}

function TopBar({ devOpen, onToggleDev }: { devOpen: boolean; onToggleDev: () => void }) {
  return (
    <header className="sticky top-0 z-30 border-b border-rule bg-midnight">
      <div className="mx-auto flex w-full max-w-[84rem] flex-wrap items-center justify-between gap-x-4 gap-y-3 px-4 py-3 sm:px-8">
        <div className="flex items-center gap-4 lg:hidden">
          <Wordmark compact />
        </div>
        <div className="hidden lg:block" />
        <div className="contents lg:flex lg:flex-wrap lg:items-center lg:gap-3">
          <span className="order-2 ml-auto lg:hidden">
            <ServiceStatus compact />
          </span>
          <div className="order-4 w-full lg:order-none lg:w-auto">
            <IdentityControls />
          </div>
          <button
            type="button"
            onClick={onToggleDev}
            aria-pressed={devOpen}
            aria-controls="dev-panel"
            title="Developer panel (`)"
            className={cx(
              "signage order-3 inline-flex min-h-10 items-center gap-2 rounded-md border px-3 text-[0.75rem] font-bold transition-colors duration-150 lg:order-none",
              devOpen ? "border-porcelain bg-panel-raised text-porcelain" : "border-rule-strong text-porcelain-2 hover:border-porcelain-3 hover:text-porcelain",
            )}
          >
            <TerminalIcon className="size-4" />
            <span className="max-sm:sr-only">Developer</span>
            <kbd aria-hidden className="hidden rounded border border-rule-strong px-1.5 font-mono text-[0.6875rem] normal-case text-porcelain-3 sm:inline">
              `
            </kbd>
          </button>
        </div>
      </div>
    </header>
  );
}

/** Narrow screens: the pages as a bottom tab bar, each tab a station tick. */
function BottomTabs() {
  const { visible, isActive } = useLinks();
  return (
    <nav aria-label="Main" className="fixed inset-x-0 bottom-0 z-30 border-t border-rule bg-panel lg:hidden">
      <ul className="flex">
        {visible.map((link) => {
          const active = isActive(link.href);
          const Icon = link.icon;
          return (
            <li key={link.href} className="min-w-0 flex-1">
              <Link
                href={link.href}
                aria-current={active ? "page" : undefined}
                className={cx("relative flex min-h-16 flex-col items-center justify-center gap-1 px-0.5 py-1.5", active ? "text-porcelain" : "text-porcelain-3 hover:text-porcelain")}
              >
                <span aria-hidden className={cx("absolute top-0 h-[3px] w-8 rounded-b-full", active ? "bg-porcelain" : "bg-transparent")} />
                <Icon className="size-5" />
                <span className="w-full text-balance text-center text-[0.6875rem] font-semibold leading-tight">{link.label}</span>
              </Link>
            </li>
          );
        })}
      </ul>
    </nav>
  );
}

function IdentityControls() {
  const identity = useIdentity();
  const router = useRouter();

  if (identity.mode === "chabi") {
    if (!identity.user) {
      return (
        <Link href="/sign-in" className="signage inline-flex min-h-10 items-center rounded-md border border-porcelain px-4 text-[0.75rem] font-bold hover:bg-panel-raised">
          Sign in
        </Link>
      );
    }
    return (
      <div className="flex items-center gap-3 text-sm">
        <span className="inline-flex items-center gap-2 text-porcelain-2">
          <InterchangeMark className="size-5" />
          {identity.user.roles.includes("operator") ? "Operator" : "Signed in"}
        </span>
        <Button
          variant="secondary"
          onClick={async () => {
            await identity.signOut();
            // A full navigation: nothing the client router cached for the signed-in user survives.
            // eslint-disable-next-line @next/next/no-location-assign-relative-destination -- a full reload drops the cached signed-in pages
            window.location.assign("/sign-in");
          }}
        >
          <SignOutIcon className="size-4" />
          Sign out
        </Button>
      </div>
    );
  }

  // Auth off: pick which demo customer this browser is acting as.
  return (
    <div className="flex w-full items-center gap-2.5 text-sm lg:w-auto">
      <label htmlFor="demo-customer" className="signage whitespace-nowrap text-[0.6875rem] font-bold text-porcelain-3">
        Acting as
      </label>
      <Select
        id="demo-customer"
        className="min-w-0 flex-1 sm:w-52 sm:flex-none"
        value={identity.customerId ?? ""}
        onChange={(event) => {
          const value = event.target.value;
          if (value === "new") {
            identity.selectCustomer(null);
            router.push("/onboarding");
          } else {
            identity.selectCustomer(value || null);
          }
        }}
      >
        {identity.customerId === null && <option value="">No customer yet</option>}
        {identity.profiles.map((profile) => (
          <option key={profile.id} value={profile.id}>
            {profile.name}
          </option>
        ))}
        {identity.customerId !== null && !identity.profiles.some((p) => p.id === identity.customerId) && (
          <option value={identity.customerId}>Customer {identity.customerId.slice(0, 8)}</option>
        )}
        <option value="new">+ New customer…</option>
      </Select>
    </div>
  );
}
