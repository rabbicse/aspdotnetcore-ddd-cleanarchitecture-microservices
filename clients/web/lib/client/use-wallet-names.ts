"use client";

import { useEffect, useState } from "react";
import { api } from "@/lib/api";
import { useIdentity } from "./identity";

/** customer id → wallet id, for the demo customers this browser knows (a wallet never moves, so this never goes stale). */
const walletOf = new Map<string, string>();

/**
 * Wallet id → name, for the demo customers this browser knows (AUTH_MODE=none; the recipient picker lists the same
 * ones), so the departures board can say "to Tanvir Hasan" instead of an id. A customer without a wallet yet is
 * asked again next time; with Chabi sign-in there are no demo customers and the map stays empty.
 */
export function useWalletNames(): ReadonlyMap<string, string> {
  const { profiles } = useIdentity();
  const [, setResolved] = useState(0);

  useEffect(() => {
    const missing = profiles.filter((profile) => !walletOf.has(profile.id));
    if (missing.length === 0) return;
    let cancelled = false;
    void Promise.all(
      missing.map(async (profile) => {
        try {
          const wallet = await api.wallet.findWalletByCustomer(profile.id);
          if (wallet) walletOf.set(profile.id, wallet.walletId);
        } catch {
          // Not resolvable now: the board shows the id instead.
        }
      }),
    ).then(() => {
      if (!cancelled) setResolved((count) => count + 1);
    });
    return () => {
      cancelled = true;
    };
  }, [profiles]);

  const names = new Map<string, string>();
  for (const profile of profiles) {
    const walletId = walletOf.get(profile.id);
    if (walletId) names.set(walletId, profile.name);
  }
  return names;
}
