import { startPasskey } from "@/lib/server/sign-in";

/** Passwordless sign-in, step 1: a challenge for navigator.credentials.get. */
export async function POST(request: Request) {
  return startPasskey(request);
}
