import type { Service } from "../api/http";

/**
 * Server-side settings, read at request time so one image runs in any environment.
 * NEXT_PUBLIC_AUTH_MODE is inlined at build time; AUTH_MODE overrides it at run time (handy in Docker).
 */

export type AuthMode = "none" | "chabi";

export function authMode(): AuthMode {
  const value = (process.env.AUTH_MODE ?? process.env.NEXT_PUBLIC_AUTH_MODE ?? "none").trim().toLowerCase();
  return value === "chabi" ? "chabi" : "none";
}

const upstreamDefaults: Record<Service, { env: string; fallback: string }> = {
  kyc: { env: "KYC_API_URL", fallback: "http://localhost:8080" },
  wallet: { env: "WALLET_API_URL", fallback: "http://localhost:18081" },
  sandbox: { env: "SANDBOX_URL", fallback: "http://localhost:18099" },
};

export function isService(value: string): value is Service {
  return Object.hasOwn(upstreamDefaults, value);
}

export function upstreamUrl(service: Service): string {
  const { env, fallback } = upstreamDefaults[service];
  return (process.env[env] || fallback).replace(/\/+$/, "");
}

export interface ChabiSettings {
  url: string;
  clientId: string;
}

/** Chabi's base URL as this server reaches it, and the public application `wallet-app`'s client_id. */
export function chabiSettings(): ChabiSettings {
  const clientId = process.env.CHABI_CLIENT_ID ?? "";
  if (!clientId) throw new Error("CHABI_CLIENT_ID is not set (the wallet-app client_id; see docs/identity.md).");
  return { url: (process.env.CHABI_URL || "http://localhost:18080").replace(/\/+$/, ""), clientId };
}
