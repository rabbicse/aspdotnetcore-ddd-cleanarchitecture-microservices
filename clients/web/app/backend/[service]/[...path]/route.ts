import { authMode, isService, upstreamUrl } from "@/lib/server/config";
import { buildUpstreamUrl, pickRequestHeaders, pickResponseHeaders, problemResponse } from "@/lib/server/proxy";
import { isHttps, resolveSession, sessionExpiredHeader } from "@/lib/server/session";

/**
 * /backend/{kyc|wallet}/… → the API gateway's route ({GATEWAY_URL}/kyc/…, {GATEWAY_URL}/wallet/…; KYC_API_URL or
 * WALLET_API_URL bypass it), /backend/sandbox/… → the message sandbox (SANDBOX_URL, a dev tool the gateway does not
 * route). The browser only ever talks to this origin: no CORS, and in Chabi mode the access token is added here, from
 * the httpOnly session cookie, so it never reaches browser code. The gateway forwards it to the service unchanged.
 */

const timeoutMs = 20_000;

type Context = { params: Promise<{ service: string; path: string[] }> };

async function proxy(request: Request, context: Context): Promise<Response> {
  const { service, path } = await context.params;
  if (!isService(service)) return problemResponse(404, "Not Found", `Unknown service "${service}".`);

  const base = upstreamUrl(service);
  const target = buildUpstreamUrl(base, path, new URL(request.url).search);
  if (!target) return problemResponse(400, "Bad Request", "Invalid path.");

  // The sandbox is a local tool with no auth; the token is only for the APIs that verify it.
  const state = authMode() === "chabi" && service !== "sandbox" ? await resolveSession(isHttps(request)) : null;
  const session = state?.session ?? null;

  const hasBody = request.method !== "GET" && request.method !== "HEAD";
  let upstream: Response;
  try {
    upstream = await fetch(target, {
      method: request.method,
      headers: pickRequestHeaders(request.headers, session?.accessToken ?? null),
      body: hasBody ? await request.arrayBuffer() : undefined,
      redirect: "manual",
      cache: "no-store",
      signal: AbortSignal.timeout(timeoutMs),
    });
  } catch {
    return problemResponse(502, "Service unavailable", `The ${service} service could not be reached.`);
  }

  // 304/204 and friends must not carry a body.
  const body = upstream.status === 204 || upstream.status === 304 ? null : upstream.body;
  const headers = pickResponseHeaders(upstream.headers, { base, service });
  // Signed out underneath the page (the refresh token was refused, or there never was a session): the browser goes
  // back to sign-in instead of showing a 401 (lib/api/http.ts).
  if (state?.signedOut && upstream.status === 401) headers.set(sessionExpiredHeader, "expired");
  return new Response(body, { status: upstream.status, headers });
}

export { proxy as GET, proxy as POST, proxy as PUT, proxy as DELETE };
