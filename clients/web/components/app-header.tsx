"use client";

import Link from "next/link";
import { usePathname, useRouter } from "next/navigation";
import { useIdentity } from "@/lib/client/identity";
import { Button, Select, cx } from "./ui";

const links = [
  { href: "/", label: "Overview" },
  { href: "/onboarding", label: "Onboarding" },
  { href: "/wallet", label: "Wallet" },
  { href: "/notifications", label: "Notifications" },
  { href: "/operator", label: "Operator" },
];

export function AppHeader() {
  const pathname = usePathname();
  return (
    <header className="border-b border-border bg-surface">
      <div className="mx-auto flex w-full max-w-5xl flex-wrap items-center justify-between gap-x-6 gap-y-3 px-4 py-3 sm:px-6">
        <Link href="/" className="flex items-center gap-2 font-semibold tracking-tight">
          <span aria-hidden className="grid size-8 place-items-center rounded-lg bg-accent text-lg text-accent-text">
            ৳
          </span>
          Taka Wallet
        </Link>
        <IdentityControls />
        <nav aria-label="Main" className="-mx-1 flex w-full gap-1 overflow-x-auto">
          {links.map((link) => {
            const active = link.href === "/" ? pathname === "/" : pathname.startsWith(link.href);
            return (
              <Link
                key={link.href}
                href={link.href}
                aria-current={active ? "page" : undefined}
                className={cx(
                  "whitespace-nowrap rounded-lg px-3 py-1.5 text-sm transition-colors",
                  active ? "bg-accent-soft font-medium text-accent" : "text-muted hover:bg-surface-muted hover:text-text",
                )}
              >
                {link.label}
              </Link>
            );
          })}
        </nav>
      </div>
    </header>
  );
}

function IdentityControls() {
  const identity = useIdentity();
  const router = useRouter();

  if (identity.mode === "chabi") {
    if (!identity.user) {
      return (
        <Link href="/sign-in" className="text-sm font-medium text-accent hover:underline">
          Sign in
        </Link>
      );
    }
    return (
      <div className="flex items-center gap-3 text-sm">
        <span className="text-muted">{identity.user.roles.includes("operator") ? "Operator" : "Signed in"}</span>
        <Button
          variant="secondary"
          onClick={async () => {
            await identity.signOut();
            router.push("/sign-in");
          }}
        >
          Sign out
        </Button>
      </div>
    );
  }

  // Auth off: pick which demo customer this browser is acting as.
  return (
    <div className="flex items-center gap-2 text-sm">
      <label htmlFor="demo-customer" className="whitespace-nowrap text-muted">
        Acting as
      </label>
      <Select
        id="demo-customer"
        className="w-48"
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
