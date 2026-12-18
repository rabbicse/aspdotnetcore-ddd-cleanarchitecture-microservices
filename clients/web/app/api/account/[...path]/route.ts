import { handleAccount } from "@/lib/server/account";

/** The security page's calls to Chabi's /api/v1/users/me/…, with the session's access token (lib/server/account.ts). */

type Context = { params: Promise<{ path: string[] }> };

async function account(request: Request, context: Context): Promise<Response> {
  const { path } = await context.params;
  return handleAccount(request, path);
}

export { account as GET, account as POST, account as DELETE };
