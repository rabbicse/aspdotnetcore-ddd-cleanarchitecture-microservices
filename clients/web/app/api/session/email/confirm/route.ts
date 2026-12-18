import { confirmVerificationEmail } from "@/lib/server/sign-in";

/** Confirms an email address with the token from the email. */
export async function POST(request: Request) {
  return confirmVerificationEmail(request);
}
