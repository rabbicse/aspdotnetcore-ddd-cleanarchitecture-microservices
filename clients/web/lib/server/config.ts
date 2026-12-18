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

/**
 * Where /backend/{service} goes. KYC and Wallet are reached through the API gateway (GATEWAY_URL, YARP in
 * microservices/Gateway), on its route prefix: /backend/kyc/api/x → {GATEWAY_URL}/kyc/api/x. KYC_API_URL or
 * WALLET_API_URL, when set, bypass the gateway for that service (a service run on its own, without the stack).
 * The message sandbox is a dev tool, not a service of the platform: the gateway has no route for it, so it stays direct.
 */
const upstreams: Record<Service, { env: string; gatewayPrefix?: string; fallback?: string }> = {
  kyc: { env: "KYC_API_URL", gatewayPrefix: "/kyc" },
  wallet: { env: "WALLET_API_URL", gatewayPrefix: "/wallet" },
  sandbox: { env: "SANDBOX_URL", fallback: "http://localhost:18099" },
};

const trimSlashes = (url: string) => url.trim().replace(/\/+$/, "");

export function isService(value: string): value is Service {
  return Object.hasOwn(upstreams, value);
}

/** The API gateway as this server reaches it (compose: http://gateway:8080; the host port is 18090). */
export function gatewayUrl(): string {
  return trimSlashes(process.env.GATEWAY_URL || "http://localhost:18090");
}

export function upstreamUrl(service: Service): string {
  const { env, gatewayPrefix, fallback } = upstreams[service];
  const direct = process.env[env]?.trim();
  if (direct) return trimSlashes(direct);
  return gatewayPrefix ? `${gatewayUrl()}${gatewayPrefix}` : trimSlashes(fallback ?? "");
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
