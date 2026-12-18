"use client";

import { ApiError, notifySessionExpired, type ProblemDetails } from "@/lib/api/http";
import { devBus } from "@/lib/devbus";

/**
 * The browser's calls to this app's own sign-in and account route handlers (/api/session/…, /api/account/…). They
 * answer JSON or RFC 9457 problems; tokens never come back, only what the page shows next.
 */

export async function post<T = unknown>(path: string, body: unknown = {}): Promise<{ status: number; data: T | null }> {
  return call<T>("POST", path, body);
}

export async function get<T = unknown>(path: string): Promise<T> {
  return (await call<T>("GET", path)).data as T;
}

export async function remove(path: string): Promise<void> {
  await call("DELETE", path);
}

async function call<T>(method: string, path: string, body?: unknown): Promise<{ status: number; data: T | null }> {
  // Journalled for the developer panel: method, path and status only, never the body (passwords, codes).
  const journal = devBus.startHttp({ method, url: path });
  let response: Response;
  try {
    response = await fetch(path, {
      method,
      headers: body === undefined ? { Accept: "application/json" } : { Accept: "application/json", "Content-Type": "application/json" },
      body: body === undefined ? undefined : JSON.stringify(body),
      cache: "no-store",
    });
  } catch {
    journal(null);
    throw new ApiError(0, { title: "Network error", detail: "This app's server could not be reached." });
  }
  journal(response);
  const text = await response.text();
  let data: unknown = null;
  try {
    data = text ? JSON.parse(text) : null;
  } catch {
    data = null;
  }
  if (response.status === 401 && response.headers.get("x-session") === "expired") notifySessionExpired();
  if (!response.ok) throw new ApiError(response.status, (data ?? {}) as ProblemDetails);
  return { status: response.status, data: data as T | null };
}

/** Chabi's stable error code, which the route handlers pass on in the problem (`code`). */
export function errorCodeOf(error: unknown): string | undefined {
  if (!(error instanceof ApiError)) return undefined;
  const code = (error.problem as { code?: unknown }).code;
  return typeof code === "string" ? code : undefined;
}
