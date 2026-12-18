import { finishMfa } from "@/lib/server/sign-in";

/** The second sign-in step: a code (TOTP or recovery) or a security key's answer; the mfa_token is in a cookie. */
export async function POST(request: Request) {
  return finishMfa(request);
}
