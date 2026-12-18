/**
 * Pure helpers for the /backend proxy route, kept apart from the route so they can be unit tested.
 */

/** Request headers the browser may pass to a service. Cookies and anything else stay here. */
const forwardedRequestHeaders = ["accept", "content-type", "idempotency-key", "if-match", "x-correlation-id"];

/** Response headers the browser may see. */
const forwardedResponseHeaders = ["content-type", "location", "idempotency-replayed", "retry-after", "etag", "x-correlation-id"];

/**
 * Joins the upstream base, the path segments and the query string. Each segment is re-encoded, and dot segments
 * are refused, so a request cannot climb out of the service's base path.
 */
export function buildUpstreamUrl(base: string, segments: string[], search: string): string | null {
  if (segments.some((segment) => segment === "" || segment === "." || segment === "..")) return null;
  const path = segments.map(encodeURIComponent).join("/");
  return `${base}/${path}${search}`;
}

export function pickRequestHeaders(source: Headers, accessToken: string | null): Headers {
  const headers = new Headers();
  for (const name of forwardedRequestHeaders) {
    const value = source.get(name);
    if (value !== null) headers.set(name, value);
  }
  if (accessToken) headers.set("authorization", `Bearer ${accessToken}`);
  return headers;
}

/**
 * Response headers for the browser. With `upstream` (the base the request went to) and `service`, a `Location` on that
 * base is turned into this app's own path: the gateway answers `/kyc/api/customers/7` (it puts its route prefix back),
 * a service reached directly `/api/customers/7` or `http://api:8080/api/customers/7`; the browser gets
 * `/backend/kyc/api/customers/7` either way, which it can follow. Locations elsewhere (another host, a relative
 * reference without a leading slash, a path outside the base) are passed on unchanged.
 */
export function pickResponseHeaders(source: Headers, upstream?: { base: string; service: string }): Headers {
  const headers = new Headers();
  for (const name of forwardedResponseHeaders) {
    const value = source.get(name);
    if (value !== null) headers.set(name, value);
  }
  const location = headers.get("location");
  if (location !== null && upstream) headers.set("location", rewriteLocation(location, upstream.base, upstream.service));
  headers.set("cache-control", "no-store");
  return headers;
}

export function rewriteLocation(location: string, base: string, service: string): string {
  const isRootPath = location.startsWith("/") && !location.startsWith("//");
  if (!isRootPath && !/^https?:\/\//i.test(location)) return location;
  let baseUrl: URL;
  let target: URL;
  try {
    baseUrl = new URL(`${base.replace(/\/+$/, "")}/`);
    target = new URL(location, baseUrl);
  } catch {
    return location;
  }
  if (target.origin !== baseUrl.origin) return location;
  const basePath = baseUrl.pathname.replace(/\/+$/, "");
  const path = target.pathname;
  if (basePath && path !== basePath && !path.startsWith(`${basePath}/`)) return location;
  return `/backend/${service}${path.slice(basePath.length)}${target.search}${target.hash}`;
}

export function problemResponse(status: number, title: string, detail: string): Response {
  return Response.json(
    { title, status, detail },
    { status, headers: { "content-type": "application/problem+json", "cache-control": "no-store" } },
  );
}
