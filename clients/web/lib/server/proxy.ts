/**
 * Pure helpers for the /backend proxy route, kept apart from the route so they can be unit tested.
 */

/** Request headers the browser may pass to a service. Cookies and anything else stay here. */
const forwardedRequestHeaders = ["accept", "content-type", "idempotency-key", "if-match"];

/** Response headers the browser may see. */
const forwardedResponseHeaders = ["content-type", "location", "idempotency-replayed", "retry-after", "etag"];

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

export function pickResponseHeaders(source: Headers): Headers {
  const headers = new Headers();
  for (const name of forwardedResponseHeaders) {
    const value = source.get(name);
    if (value !== null) headers.set(name, value);
  }
  headers.set("cache-control", "no-store");
  return headers;
}

export function problemResponse(status: number, title: string, detail: string): Response {
  return Response.json(
    { title, status, detail },
    { status, headers: { "content-type": "application/problem+json", "cache-control": "no-store" } },
  );
}
