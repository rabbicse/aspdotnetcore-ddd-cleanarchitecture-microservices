/**
 * The one way the browser talks to the backend: through this app's own proxy at /backend/{service}/…
 * (app/backend/[service]/[...path]/route.ts), so there is no CORS and no token in browser code.
 * Errors from the services are RFC 9457 problem details; they become an ApiError.
 */

import { devBus } from "../devbus";

export type Service = "kyc" | "wallet" | "sandbox";

/**
 * Fired on `window` when the server says the session is gone (a `401` with `x-session: expired`: Chabi refused the
 * refresh token, or the session was ended elsewhere). lib/client/identity.tsx then sends the user to sign-in.
 * Never fired with AUTH_MODE=none.
 */
export const sessionExpiredEvent = "wallet:session-expired";

export function notifySessionExpired(): void {
  if (typeof window !== "undefined") window.dispatchEvent(new Event(sessionExpiredEvent));
}

export interface ProblemDetails {
  type?: string;
  title?: string;
  status?: number;
  detail?: string;
  /** Validation failures by field (ASP.NET Core's ValidationProblemDetails). */
  errors?: Record<string, string[]>;
  traceId?: string;
}

export class ApiError extends Error {
  /** HTTP status; 0 when no response arrived (network failure, timeout). */
  readonly status: number;
  readonly problem: ProblemDetails;

  constructor(status: number, problem: ProblemDetails) {
    super(describeProblem(status, problem));
    this.name = "ApiError";
    this.status = status;
    this.problem = problem;
  }

  /**
   * Whether the outcome is unknown and the same request may be sent again: nothing arrived, the server failed,
   * or it asked us to slow down. A 4xx is a definite answer.
   */
  get retryable(): boolean {
    return this.status === 0 || this.status === 408 || this.status === 429 || this.status >= 500;
  }
}

/** One line for people: the title, the detail and any validation messages. */
export function describeProblem(status: number, problem: ProblemDetails): string {
  const parts: string[] = [];
  if (problem.title) parts.push(problem.title);
  if (problem.detail && problem.detail !== problem.title) parts.push(problem.detail);
  for (const messages of Object.values(problem.errors ?? {})) parts.push(...messages);
  if (parts.length === 0) parts.push(status === 0 ? "The service could not be reached." : `Request failed (${status}).`);
  return parts.join(" ");
}

export interface ApiResponse<T> {
  status: number;
  data: T;
  headers: Headers;
}

export interface RequestOptions {
  method?: "GET" | "POST" | "PUT" | "DELETE";
  /** Sent as JSON. */
  body?: unknown;
  headers?: Record<string, string>;
  signal?: AbortSignal;
}

export type Fetch = typeof fetch;

export interface HttpClient {
  request<T>(service: Service, path: string, options?: RequestOptions): Promise<ApiResponse<T>>;
}

/**
 * @param fetchImpl injectable for tests; defaults to the global fetch, looked up per call.
 * @param baseUrl prefix for the proxy; empty in the browser (same origin).
 */
export function createHttpClient(fetchImpl?: Fetch, baseUrl = ""): HttpClient {
  return {
    async request<T>(service: Service, path: string, options: RequestOptions = {}): Promise<ApiResponse<T>> {
      const headers: Record<string, string> = { Accept: "application/json", ...options.headers };
      let body: string | undefined;
      if (options.body !== undefined) {
        headers["Content-Type"] = "application/json";
        body = JSON.stringify(options.body);
      }

      const method = options.method ?? "GET";
      // The developer panel's journal (lib/devbus.ts): method, path, status, time and the trace headers only.
      const journal = devBus.startHttp({ method, url: `/backend/${service}${path}`, headers });
      let response: Response;
      try {
        response = await (fetchImpl ?? fetch)(`${baseUrl}/backend/${service}${path}`, {
          method,
          headers,
          body,
          signal: options.signal,
          cache: "no-store",
        });
      } catch (error) {
        journal(null);
        if (error instanceof DOMException && error.name === "AbortError") throw error;
        throw new ApiError(0, { title: "Network error", detail: `The ${service} service could not be reached.` });
      }
      journal(response);

      const data = await readBody(response);
      if (response.status === 401 && response.headers.get("x-session") === "expired") notifySessionExpired();
      if (!response.ok) {
        const problem: ProblemDetails = isObject(data) ? (data as ProblemDetails) : {};
        throw new ApiError(response.status, { status: response.status, ...problem });
      }
      return { status: response.status, data: data as T, headers: response.headers };
    },
  };
}

async function readBody(response: Response): Promise<unknown> {
  if (response.status === 204) return null;
  const text = await response.text();
  if (text === "") return null;
  const type = response.headers.get("Content-Type") ?? "";
  if (!type.includes("json")) return text;
  try {
    return JSON.parse(text);
  } catch {
    return text;
  }
}

function isObject(value: unknown): value is Record<string, unknown> {
  return typeof value === "object" && value !== null && !Array.isArray(value);
}
