import { signIn } from "@/lib/server/sign-in";

export async function POST(request: Request) {
  return signIn(request, { register: false });
}
