"use client";

import { useRouter } from "next/navigation";
import { createContext, useCallback, useContext, useEffect, useMemo, useState, type ReactNode } from "react";
import { api } from "@/lib/api";
import { sessionExpiredEvent } from "@/lib/api/http";
import { signInPath } from "@/lib/return-to";
import type { AuthMode } from "@/lib/server/config";
import { readJson, removeByPrefix, writeJson } from "./storage";

/**
 * Who is using the app, and which KYC customer they are.
 *
 * - AUTH_MODE=none (the default; the Docker stack runs with auth off): no sign-in. "Demo customers" created in
 *   this browser are kept in localStorage and one is picked in the header, so a single browser can play both
 *   sides of a transfer.
 * - AUTH_MODE=chabi: the user signs in through Chabi. Their customer record comes from GET /api/customers/me;
 *   until KYC offers it, the id registered from this browser is remembered per user. Signing out (or the server
 *   saying the session is gone) forgets what this browser kept for the user and goes back to sign-in.
 */

export interface SignedInUser {
  id: string;
  /** Chabi's session id of this sign-in (marks "this session" in the sessions list). */
  sessionId?: string;
  roles: string[];
  permissions: string[];
}

export interface DemoProfile {
  id: string;
  name: string;
}

interface Identity {
  mode: AuthMode;
  /** False until the session (Chabi mode) and the stored customer are known. */
  ready: boolean;
  user: SignedInUser | null;
  customerId: string | null;
  /** Demo customers known to this browser (none mode). */
  profiles: DemoProfile[];
  rememberCustomer: (profile: DemoProfile) => void;
  selectCustomer: (id: string | null) => void;
  forgetCustomer: (id: string) => void;
  reloadSession: () => Promise<void>;
  signOut: () => Promise<void>;
}

const IdentityContext = createContext<Identity | null>(null);

const profilesKey = "wallet-web:demo-profiles";
const currentKey = "wallet-web:demo-current";
const userCustomerKey = (userId: string) => `wallet-web:customer:${userId}`;
/**
 * What a signed-in user leaves in localStorage: their customer id. `wallet-web:operations:` is what older versions
 * kept (the wallet's history now comes from Wallet); still cleared so an old browser forgets it too.
 */
const perUserPrefixes = ["wallet-web:customer:", "wallet-web:operations:"];

/** Whether the user may open the back office: KYC's operator permissions (always, with auth off). */
export function isOperator(identity: { mode: AuthMode; user: SignedInUser | null }): boolean {
  if (identity.mode === "none") return true;
  const permissions = identity.user?.permissions ?? [];
  return permissions.includes("kyc:read") || permissions.includes("kyc:review");
}

async function fetchSessionUser(): Promise<SignedInUser | null> {
  try {
    const response = await fetch("/api/session", { cache: "no-store" });
    const body = (await response.json()) as { user: SignedInUser | null };
    return body.user;
  } catch {
    return null;
  }
}

export function IdentityProvider({ mode, children }: { mode: AuthMode; children: ReactNode }) {
  const router = useRouter();
  const [sessionLoaded, setSessionLoaded] = useState(mode === "none");
  const [user, setUser] = useState<SignedInUser | null>(null);
  const [profiles, setProfiles] = useState<DemoProfile[]>([]);
  const [customerId, setCustomerId] = useState<string | null>(null);
  const [customerLoaded, setCustomerLoaded] = useState(false);

  const reloadSession = useCallback(async () => {
    if (mode !== "chabi") return;
    setUser(await fetchSessionUser());
    setSessionLoaded(true);
  }, [mode]);

  // Chabi mode: ask the server who is signed in (the tokens are in httpOnly cookies).
  useEffect(() => {
    if (mode !== "chabi") return;
    let cancelled = false;
    void fetchSessionUser().then((signedIn) => {
      if (cancelled) return;
      setUser(signedIn);
      setSessionLoaded(true);
    });
    return () => {
      cancelled = true;
    };
  }, [mode]);

  // Find the customer: localStorage in none mode; KYC's /me (or the remembered id) in Chabi mode.
  useEffect(() => {
    if (!sessionLoaded) return;
    let cancelled = false;

    const resolve = async (): Promise<string | null> => {
      if (mode === "none") {
        const stored = readJson<DemoProfile[]>(profilesKey, []);
        setProfiles(stored);
        const current = readJson<string | null>(currentKey, null);
        return current ?? stored[0]?.id ?? null;
      }
      if (!user) return null;
      try {
        const mine = await api.kyc.getMyCustomer();
        if (mine) return mine.id;
      } catch {
        // /me not available (older KYC) or not reachable: fall back to the id remembered in this browser.
      }
      return readJson<string | null>(userCustomerKey(user.id), null);
    };

    void resolve().then((id) => {
      if (cancelled) return;
      setCustomerId(id);
      setCustomerLoaded(true);
    });
    return () => {
      cancelled = true;
    };
  }, [mode, sessionLoaded, user]);

  const selectCustomer = useCallback(
    (id: string | null) => {
      setCustomerId(id);
      if (mode === "none") writeJson(currentKey, id);
      else if (user) writeJson(userCustomerKey(user.id), id);
    },
    [mode, user],
  );

  const rememberCustomer = useCallback(
    (profile: DemoProfile) => {
      if (mode === "none") {
        setProfiles((previous) => {
          const next = [...previous.filter((item) => item.id !== profile.id), profile];
          writeJson(profilesKey, next);
          return next;
        });
      }
      selectCustomer(profile.id);
    },
    [mode, selectCustomer],
  );

  const forgetCustomer = useCallback(
    (id: string) => {
      setProfiles((previous) => {
        const next = previous.filter((item) => item.id !== id);
        writeJson(profilesKey, next);
        return next;
      });
      if (customerId === id) selectCustomer(null);
    },
    [customerId, selectCustomer],
  );

  const forgetUser = useCallback(() => {
    removeByPrefix(...perUserPrefixes);
    setUser(null);
    setCustomerId(null);
  }, []);

  const signOut = useCallback(async () => {
    await fetch("/api/session", { method: "DELETE" }).catch(() => undefined);
    forgetUser();
  }, [forgetUser]);

  // The server says the session is gone (a refused refresh token, a session ended elsewhere): back to sign-in, and
  // back to this page afterwards.
  useEffect(() => {
    if (mode !== "chabi") return;
    const onExpired = () => {
      forgetUser();
      router.replace(signInPath(`${window.location.pathname}${window.location.search}`));
    };
    window.addEventListener(sessionExpiredEvent, onExpired);
    return () => window.removeEventListener(sessionExpiredEvent, onExpired);
  }, [mode, forgetUser, router]);

  const value = useMemo<Identity>(
    () => ({
      mode,
      ready: sessionLoaded && (customerLoaded || (mode === "chabi" && !user)),
      user,
      customerId,
      profiles,
      rememberCustomer,
      selectCustomer,
      forgetCustomer,
      reloadSession,
      signOut,
    }),
    [mode, sessionLoaded, customerLoaded, user, customerId, profiles, rememberCustomer, selectCustomer, forgetCustomer, reloadSession, signOut],
  );

  return <IdentityContext.Provider value={value}>{children}</IdentityContext.Provider>;
}

export function useIdentity(): Identity {
  const identity = useContext(IdentityContext);
  if (!identity) throw new Error("useIdentity must be used inside <IdentityProvider>.");
  return identity;
}
