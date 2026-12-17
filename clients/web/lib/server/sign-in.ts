import { ChabiError, login, register } from "./chabi";
import { authMode } from "./config";
import { problemResponse } from "./proxy";
import { isHttps, saveTokens } from "./session";

/** Messages for Chabi's stable error codes; anything else gets a generic one. */
const messages: Record<string, string> = {
  invalid_credentials: "The email or password is wrong.",
  account_locked: "Too many attempts. Try again in a few minutes.",
  rate_limited: "Too many attempts. Try again in a few minutes.",
  account_disabled: "This account is disabled.",
  email_not_verified: "Verify your email address first.",
  mfa_required: "This account uses multi-factor authentication, which this demo does not support.",
  email_taken: "An account with this email already exists. Sign in instead.",
  conflict: "An account with this email already exists. Sign in instead.",
  weak_password: "Choose a longer password.",
  invalid_request: "Check the email and password.",
  invalid_client: "The app's client_id is not accepted by Chabi (check CHABI_CLIENT_ID).",
  unreachable: "The identity provider could not be reached.",
};

/** Signs in (optionally registering first) and keeps the tokens in httpOnly cookies. */
export async function signIn(request: Request, { register: withRegistration }: { register: boolean }) {
  if (authMode() !== "chabi") return problemResponse(404, "Not Found", "Sign-in is off (AUTH_MODE=none).");

  const input = await readInput(request);
  if (!input) return problemResponse(400, "Bad Request", "Send an email and a password.");

  try {
    if (withRegistration) await register(input.name, input.email, input.password);
    await saveTokens(await login(input.email, input.password), isHttps(request));
    return new Response(null, { status: 204 });
  } catch (error) {
    if (error instanceof ChabiError) {
      const status = error.status >= 500 ? 502 : error.status;
      return problemResponse(status, "Sign-in failed", messages[error.code] ?? `Chabi answered ${error.code}.`);
    }
    return problemResponse(500, "Sign-in failed", "Something went wrong.");
  }
}

async function readInput(request: Request) {
  try {
    const body = (await request.json()) as Record<string, unknown>;
    const email = typeof body.email === "string" ? body.email.trim() : "";
    const password = typeof body.password === "string" ? body.password : "";
    const name = typeof body.name === "string" ? body.name.trim() : "";
    return email && password ? { email, password, name } : null;
  } catch {
    return null;
  }
}
