/**
 * Where to go after signing in: `returnTo` from the query, only when it is a path on this site. Anything else (an
 * absolute URL, a protocol-relative `//host`, a backslash trick, control characters, the auth pages themselves) falls
 * back to the overview, so the sign-in page cannot be used to send someone to another site.
 */

const authPages = ["/sign-in", "/forgot-password", "/reset-password", "/verify-email"];

export function safeReturnTo(value: string | string[] | null | undefined, fallback = "/"): string {
  const candidate = Array.isArray(value) ? value[0] : value;
  if (!candidate || candidate.length > 2048) return fallback;
  if (!candidate.startsWith("/") || candidate.startsWith("//") || candidate.startsWith("/\\")) return fallback;
  if (/[\u0000-\u001f\u007f\\]/.test(candidate)) return fallback;
  let url: URL;
  try {
    url = new URL(candidate, "http://same.invalid");
  } catch {
    return fallback;
  }
  if (url.origin !== "http://same.invalid") return fallback;
  if (authPages.some((page) => url.pathname === page || url.pathname.startsWith(`${page}/`))) return fallback;
  return `${url.pathname}${url.search}${url.hash}`;
}

/** /sign-in?returnTo=<the page>, for a page that needs a signed-in user. */
export function signInPath(returnTo: string): string {
  const target = safeReturnTo(returnTo);
  return target === "/" ? "/sign-in" : `/sign-in?returnTo=${encodeURIComponent(target)}`;
}
