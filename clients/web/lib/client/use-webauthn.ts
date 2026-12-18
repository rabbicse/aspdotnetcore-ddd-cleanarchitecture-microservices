"use client";

import { useSyncExternalStore } from "react";
import { webAuthnSupported } from "@/lib/webauthn";

const subscribe = () => () => undefined;

/** Whether this browser has WebAuthn; false while rendering on the server, so the first render matches. */
export function useWebAuthnSupported(): boolean {
  return useSyncExternalStore(subscribe, webAuthnSupported, () => false);
}
