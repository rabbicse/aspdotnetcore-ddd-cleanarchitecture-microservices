import { requestPasswordReset } from "@/lib/server/sign-in";

/** Emails a password-reset link (always 202). */
export async function POST(request: Request) {
  return requestPasswordReset(request);
}
