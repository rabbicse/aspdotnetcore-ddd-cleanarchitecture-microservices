import { finishPasswordReset } from "@/lib/server/sign-in";

/** Sets a new password with the token from the email. */
export async function POST(request: Request) {
  return finishPasswordReset(request);
}
