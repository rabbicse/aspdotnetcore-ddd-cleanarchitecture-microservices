import { requestVerificationEmail } from "@/lib/server/sign-in";

/** Re-sends the verification email (always 202). */
export async function POST(request: Request) {
  return requestVerificationEmail(request);
}
