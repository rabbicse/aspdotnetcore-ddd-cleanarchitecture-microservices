import { startMfaWebAuthn } from "@/lib/server/sign-in";

/** A challenge for the user's security keys at the second step. */
export async function POST(request: Request) {
  return startMfaWebAuthn(request);
}
