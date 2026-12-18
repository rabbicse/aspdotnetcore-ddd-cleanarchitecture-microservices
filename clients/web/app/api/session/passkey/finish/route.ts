import { finishPasskey } from "@/lib/server/sign-in";

/** Passwordless sign-in, step 2: the passkey's answer; the tokens go into cookies. */
export async function POST(request: Request) {
  return finishPasskey(request);
}
