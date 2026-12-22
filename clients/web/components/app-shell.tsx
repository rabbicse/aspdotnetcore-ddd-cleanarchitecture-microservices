"use client";

import Link from "next/link";
import { usePathname, useRouter } from "next/navigation";
import type { ComponentType, ReactNode, SVGProps } from "react";
import { useBacktickToggle, useDevBus, useDevPanel, useLocalTime } from "@/lib/client/dev-panel-state";
import { isOperator, useIdentity } from "@/lib/client/identity";
import type { Theme } from "@/lib/theme";
import { Wordmark } from "./brand";
import { DevPanel } from "./dev-panel";
import { IdentityIcon, InboxIcon, MapIcon, OperatorIcon, ShieldIcon, SignOutIcon, TerminalIcon, WalletIcon } from "./icons";
import { ThemeSwitch } from "./theme-switch";
import { Button, Select, cx } from "./ui";

/**
 * The frame of every page: the coloured rail on the left (wide screens) or a coloured top bar and a bottom tab bar
 * (narrow ones), who you are acting as, the theme switch, and the developer panel docked on the right.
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

export function AppShell({ theme, children }: { theme: Theme; children: ReactNode }) {
  const panel = useDevPanel();
  useBacktickToggle(panel.toggle);

  return (
    <div className="flex min-h-screen">
      <SideRail />
      <div className="flex min-w-0 flex-1 flex-col pb-20 lg:pb-0">
        <TopBar theme={theme} devOpen={panel.open} onToggleDev={panel.toggle} />
        <main id="main" className="@container w-full min-w-0 flex-1 px-4 py-6 sm:px-8 lg:pt-7 2xl:px-12">
          {children}
        </main>
        <footer className="w-full px-4 pb-8 pt-2 text-[0.875rem] text-fg-3 sm:px-8 2xl:px-12">
          A showcase client: amounts are demo money in BDT; nothing here moves real funds.
        </footer>
      </div>
      {panel.open && <DevPanel onClose={panel.close} />}
      <BottomTabs />
    </div>
  );
}

/** The rail: the wordmark, the pages, and the service status at the bottom, on the shell's own colour. */
function SideRail() {
  const { visible, isActive } = useLinks();
  return (
    <div className="shell hidden w-60 shrink-0 lg:block">
      <div className="shell sticky top-0 flex h-screen flex-col px-4 py-6">
        <div className="px-2.5 pb-7">
          <Wordmark />
        </div>
        <nav aria-label="Main" className="flex-1">
          <ul className="grid gap-1">
            {visible.map((link) => {
              const active = isActive(link.href);
              const Icon = link.icon;
              return (
                <li key={link.href}>
                  <Link
                    href={link.href}
                    aria-current={active ? "page" : undefined}
                    className={cx(
                      "flex min-h-11 items-center gap-3 rounded-ctl px-3.5 text-base font-semibold transition-colors duration-150",
                      active ? "shell-active" : "hover:bg-shell-strong/10 hover:text-shell-strong",
                    )}
                  >
                    <Icon className="size-5 shrink-0" />
                    {link.label}
                  </Link>
                </li>
              );
            })}
          </ul>
        </nav>
        <ServiceStatus />
      </div>
    </div>
  );
}

/** Realtime Live (the wallet's socket is open) or Polling, and the local time. Always on the shell's colour. */
function ServiceStatus({ compact = false }: { compact?: boolean }) {
  const { realtime } = useDevBus();
  const time = useLocalTime();
  const live = realtime === "live";
  const dot = <span aria-hidden className={cx("size-2.5 shrink-0 rounded-full", live ? "bg-mark-in" : "border-2 border-current")} />;
  if (compact) {
    return (
      <span className="inline-flex items-center gap-2 text-[0.875rem] font-semibold text-shell-strong">
        {dot}
        {live ? "Live" : "Polling"}
      </span>
    );
  }
  return (
    <div className="rounded-ctl bg-shell-strong/10 px-4 py-3.5">
      <h2 className="sr-only">Service status</h2>
      <div className="flex items-baseline justify-between gap-3 text-shell-strong">
        <p className="flex items-center gap-2 font-bold" aria-live="polite">
          {dot}
          {live ? "Live" : "Polling"}
        </p>
        <p className="text-[0.9375rem] font-semibold">
          <span className="sr-only">Local time </span>
          {time}
        </p>
      </div>
      <p className="mt-1 text-[0.8125rem] leading-snug">{live ? "Updates arrive as they happen" : "Pages re-read on a timer"}</p>
    </div>
  );
}

function TopBar({ theme, devOpen, onToggleDev }: { theme: Theme; devOpen: boolean; onToggleDev: () => void }) {
  return (
    <header className="relative">
      <div className="shell flex items-center justify-between gap-4 px-4 py-3.5 lg:hidden">
        <Wordmark compact />
        <ServiceStatus compact />
      </div>
      <div className="flex w-full items-center justify-end gap-2.5 px-4 pt-4 sm:gap-3 sm:px-8 2xl:px-12">
        <div className="mr-auto min-w-0 flex-1 sm:flex-none">
          <IdentityControls />
        </div>
        <ThemeSwitch initial={theme} />
        <button
          type="button"
          onClick={onToggleDev}
          aria-pressed={devOpen}
          aria-controls="dev-panel"
          title="Developer panel (`)"
          className={cx(
            "inline-flex min-h-12 shrink-0 items-center gap-2 rounded-full border px-3.5 text-[0.9375rem] font-semibold transition-colors duration-150 sm:px-4",
            devOpen ? "action-fill border-transparent" : "border-rule bg-card text-fg hover:bg-raised",
          )}
        >
          <TerminalIcon className="size-[1.15rem]" />
          <span className="max-sm:sr-only">Developer</span>
        </button>
      </div>
    </header>
  );
}

/** Narrow screens: the pages as a bottom tab bar. */
function BottomTabs() {
  const { visible, isActive } = useLinks();
  return (
    <nav aria-label="Main" className="fixed inset-x-0 bottom-0 z-30 border-t border-rule bg-card lg:hidden">
      <ul className="flex">
        {visible.map((link) => {
          const active = isActive(link.href);
          const Icon = link.icon;
          return (
            <li key={link.href} className="min-w-0 flex-1">
              <Link
                href={link.href}
                aria-current={active ? "page" : undefined}
                className={cx("flex min-h-16 flex-col items-center justify-center gap-1 px-0.5 py-1.5", active ? "text-fg" : "text-fg-3 hover:text-fg")}
              >
                <span className={cx("grid h-7 w-12 place-items-center rounded-full", active && "tab-active")}>
                  <Icon className="size-5" />
                </span>
                <span className="w-full truncate text-center text-[0.75rem] font-semibold leading-tight">{link.label}</span>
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
        <Link href="/sign-in" className="action-fill inline-flex min-h-11 items-center rounded-ctl px-5 text-[0.9375rem] font-bold">
          Sign in
        </Link>
      );
    }
    return (
      <div className="flex items-center gap-3 text-sm">
        <span className="inline-flex items-center gap-2 text-fg-2">
          <ShieldIcon className="size-5" />
          <span className="max-sm:sr-only">{identity.user.roles.includes("operator") ? "Operator" : "Signed in"}</span>
        </span>
        <Button
          variant="secondary"
          className="max-sm:min-w-11 max-sm:px-3"
          onClick={async () => {
            await identity.signOut();
            // A full navigation: nothing the client router cached for the signed-in user survives.
            // eslint-disable-next-line @next/next/no-location-assign-relative-destination -- a full reload drops the cached signed-in pages
            window.location.assign("/sign-in");
          }}
        >
          <SignOutIcon className="size-4" />
          <span className="max-sm:sr-only">Sign out</span>
        </Button>
      </div>
    );
  }

  // Auth off: pick which demo customer this browser is acting as.
  return (
    <div className="flex w-full items-center gap-2.5 text-sm lg:w-auto">
      <label htmlFor="demo-customer" className="whitespace-nowrap text-[0.875rem] font-semibold text-fg-2 max-sm:sr-only">
        Acting as
      </label>
      <Select
        id="demo-customer"
        className="min-w-0 flex-1 sm:w-56 sm:flex-none"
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
