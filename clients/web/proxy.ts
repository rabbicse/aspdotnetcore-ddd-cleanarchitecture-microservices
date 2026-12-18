import { NextResponse, type NextRequest } from "next/server";
import { authMode } from "@/lib/server/config";
import { readClaims } from "@/lib/server/jwt";
import { signInPath } from "@/lib/return-to";
import { accessCookie, refreshCookie } from "@/lib/server/session-cookies";

/**
 * Route protection on the server (Next.js 16's proxy.ts, formerly middleware.ts), in AUTH_MODE=chabi only:
 *
 * - a page asked for without a session (no refresh-token cookie) redirects to /sign-in?returnTo=<the page>
 *   (a same-site path only; lib/return-to.ts);
 * - /operator redirects users whose access token has no KYC operator permission (kyc:read or kyc:review) to the
 *   overview. The token's claims are read without verifying it: this only shapes navigation, the APIs authorize.
 *
 * The sign-in and recovery pages stay open; /api and /backend are not matched (route handlers answer 401 there, and
 * the browser goes to sign-in when the session is gone). With AUTH_MODE=none everything passes, as before.
 */

const publicPages = ["/sign-in", "/forgot-password", "/reset-password", "/verify-email"];

export function proxy(request: NextRequest) {
  if (authMode() !== "chabi") return NextResponse.next();

  const { pathname, search } = request.nextUrl;
  if (publicPages.some((page) => pathname === page || pathname.startsWith(`${page}/`))) return NextResponse.next();

  if (!request.cookies.get(refreshCookie)?.value) {
    return NextResponse.redirect(new URL(signInPath(`${pathname}${search}`), request.url));
  }

  if (pathname === "/operator" || pathname.startsWith("/operator/")) {
    const token = request.cookies.get(accessCookie)?.value;
    const claims = token ? readClaims(token) : null;
    // No readable access token (it expired and is refreshed on the next API call): the page checks again itself.
    if (claims && !claims.permissions.some((permission) => permission === "kyc:read" || permission === "kyc:review")) {
      return NextResponse.redirect(new URL("/", request.url));
    }
  }
  return NextResponse.next();
}

export const config = {
  // Pages only: not the route handlers, the proxy to the services, Next.js assets or files with an extension.
  matcher: ["/((?!api/|backend/|_next/|favicon\\.ico|.*\\..*).*)"],
};
