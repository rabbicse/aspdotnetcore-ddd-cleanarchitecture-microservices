/**
 * Pure helpers for the /backend proxy route, kept apart from the route so they can be unit tested.
 */

/** Request headers the browser may pass to a service. Cookies and anything else stay here. */
const forwardedRequestHeaders = ["accept", "content-type", "idempotency-key", "if-match", "x-correlation-id", "x-read-after"];

/** Response headers the browser may see. */
const forwardedResponseHeaders = [
  "content-type",
  "location",
  "idempotency-replayed",
  "retry-after",
  "etag",
  "x-correlation-id",
  "x-read-after",
];

/**
 * Joins the upstream base, the path segments and the query string. Each segment is re-encoded, and dot segments
 * are refused, so a request cannot climb out of the service's base path.
 */
export function buildUpstreamUrl(base: string, segments: string[], search: string): string | null {
  if (segments.some((segment) => segment === "" || segment === "." || segment === "..")) return null;
  const path = segments.map(encodeURIComponent).join("/");
  return `${base}/${path}${search}`;
}

/**
 * The headers sent upstream: the allowed ones, the bearer token, and `X-Forwarded-For` with the browser's address, so
 * the gateway (which trusts this app as a proxy) rate-limits each user on their own instead of every user sharing this
 * container's address. `trustedHops` is the number of proxies in front of this app (`WEB_TRUSTED_PROXY_HOPS`).
 */
export function pickRequestHeaders(source: Headers, accessToken: string | null, trustedHops = trustedProxyHops()): Headers {
  const headers = new Headers();
  for (const name of forwardedRequestHeaders) {
    const value = source.get(name);
    if (value !== null) headers.set(name, value);
  }
  if (accessToken) headers.set("authorization", `Bearer ${accessToken}`);
  const client = clientAddress(source, trustedHops);
  if (client) headers.set("x-forwarded-for", client);
  return headers;
}

/**
 * The browser's address. Next.js puts the socket's peer into `X-Forwarded-For` when the request has none; with
 * `trustedHops` proxies in front of this app, each appended one more entry, so the client is the entry that many
 * places from the right. Anything left of it was written by the client and is not trusted. Without a proxy in front
 * (hops 0) a client that sends its own `X-Forwarded-For` keeps it (Next.js only fills a missing header): put a proxy
 * that overwrites it in front when the web app is public, or turn on edge auth, which limits per signed-in user.
 */
export function clientAddress(source: Headers, trustedHops = 0): string | null {
  const entries = (source.get("x-forwarded-for") ?? "")
    .split(",")
    .map((entry) => entry.trim())
    .filter((entry) => entry.length > 0);
  const index = entries.length - 1 - Math.max(0, trustedHops);
  const entry = index >= 0 ? entries[index] : undefined;
  return entry !== undefined && isAddress(entry) ? entry : null;
}

function trustedProxyHops(): number {
  const hops = Number.parseInt(process.env.WEB_TRUSTED_PROXY_HOPS ?? "0", 10);
  return Number.isFinite(hops) && hops > 0 ? hops : 0;
}

/** An IPv4 or IPv6 address (Node may report an IPv4 peer as `::ffff:a.b.c.d`), no ports, no names. */
function isAddress(value: string): boolean {
  return /^(\d{1,3}\.){3}\d{1,3}$/.test(value) || (/^[0-9a-f:.]+$/i.test(value) && value.includes(":"));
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
