import {
  beginMfaWebAuthn,
  beginPasskeyLogin,
  ChabiError,
  confirmEmail,
  finishPasskeyLogin,
  forgotPassword,
  login,
  loginMfa,
  register,
  requestEmailVerification,
  resetPassword,
  type Caller,
  type Tokens,
} from "./chabi";
import { authMode } from "./config";
import { problemResponse } from "./proxy";
import { clearMfaToken, deviceToken, isHttps, mfaToken, saveMfaToken, saveTokens } from "./session";

/**
 * The sign-in route handlers (app/api/session/…): password, the MFA step (code or security key), passkeys, and
 * account recovery. Tokens go into httpOnly cookies (lib/server/session.ts); the browser only learns what to show next.
 */

/** Messages for Chabi's stable error codes; anything else gets a generic one. */
export const messages: Record<string, string> = {
  invalid_credentials: "The email or password is wrong.",
  account_locked: "Too many attempts. Try again in a few minutes.",
  rate_limited: "Too many attempts. Try again in a few minutes.",
  account_disabled: "This account is disabled.",
  email_not_verified: "Verify your email address first: open the link in the email we sent you.",
  email_taken: "An account with this email already exists. Sign in instead.",
  conflict: "An account with this email already exists. Sign in instead.",
  weak_password: "Choose a longer password.",
  validation_failed: "Check what you typed: the password must be at least 8 characters and not a common one.",
  invalid_request: "Check what you typed.",
  invalid_client: "The app's client_id is not accepted by Chabi (check CHABI_CLIENT_ID).",
  unreachable: "The identity provider could not be reached.",
  invalid_mfa_code: "That code is wrong or was already used. Try the next one.",
  invalid_mfa_token: "The sign-in took too long. Enter your email and password again.",
  mfa_unavailable: "Two-step sign-in is not available on this server (CHABI_MFA_KEY is not set).",
  mfa_busy: "Your security settings changed at the same moment. Try again.",
  mfa_already_enabled: "Two-step sign-in is already on.",
  mfa_not_enabled: "Turn on two-step sign-in with an authenticator app first.",
  mfa_not_started: "The setup expired. Start again.",
  webauthn_not_configured: "Security keys and passkeys are not set up for this app (webauthn_rp_id).",
  webauthn_not_available: "You have no security key for this app. Use a code instead.",
  invalid_webauthn_credential: "The security key's answer was not accepted. Try again.",
  invalid_webauthn_registration: "The security key could not be added. Start again.",
  too_many_webauthn_credentials: "You have 10 security keys. Remove one first.",
  webauthn_credential_exists: "This security key is already registered.",
  invalid_passkey: "The passkey was not accepted. Try again, or sign in with your password.",
  invalid_passkey_registration: "The passkey could not be added (the device must verify you with a PIN or biometrics). Start again.",
  passkey_not_discoverable: "This authenticator cannot keep a passkey. Use another one.",
  too_many_passkeys: "You have 10 passkeys. Remove one first.",
  passkey_exists: "This authenticator already holds a passkey for this app.",
  recent_sign_in_required: "Sign in again to do this.",
  invalid_verification_token: "The link is invalid, used or expired. Ask for a new one.",
  not_found: "Not found.",
};

export function chabiProblem(error: unknown, title: string): Response {
  if (error instanceof ChabiError) {
    const status = error.status >= 500 ? 502 : error.status;
    return Response.json(
      { title, status, detail: messages[error.code] ?? `Chabi answered ${error.code}.`, code: error.code },
      { status, headers: { "content-type": "application/problem+json", "cache-control": "no-store" } },
    );
  }
  return problemResponse(500, title, "Something went wrong.");
}

const chabiOff = () => problemResponse(404, "Not Found", "Sign-in is off (AUTH_MODE=none).");
const noContent = () => new Response(null, { status: 204, headers: { "cache-control": "no-store" } });

export function callerOf(request: Request): Caller {
  return { userAgent: request.headers.get("user-agent") };
}

/** The answer when the password was right but the user has MFA: what the browser shows next (no token). */
export interface MfaRequiredAnswer {
  status: "mfa_required";
  webauthn: boolean;
}

/**
 * Signs in (optionally registering first) and keeps the tokens in httpOnly cookies: 204. A user with MFA gets
 * 200 {status: "mfa_required", webauthn}; Chabi's mfa_token stays in an httpOnly cookie for the second step.
 */
export async function signIn(request: Request, { register: withRegistration }: { register: boolean }) {
  if (authMode() !== "chabi") return chabiOff();

  const input = await readCredentials(request);
  if (!input) return problemResponse(400, "Bad Request", "Send an email and a password.");

  const caller = callerOf(request);
  try {
    if (withRegistration) await register(input.name, input.email, input.password, caller);
    const result = await login(input.email, input.password, await deviceToken(), caller);
    const secure = isHttps(request);
    if (result.mfa) {
      await saveMfaToken(result.mfa.mfaToken, result.mfa.expiresIn, secure);
      return Response.json({ status: "mfa_required", webauthn: result.mfa.webauthn } satisfies MfaRequiredAnswer, {
        headers: { "cache-control": "no-store" },
      });
    }
    await saveTokens(result.tokens, secure);
    return noContent();
  } catch (error) {
    return chabiProblem(error, "Sign-in failed");
  }
}

/**
 * The MFA step: {code, rememberDevice} or {webauthnChallengeId, credential, rememberDevice}. A wrong code keeps the
 * mfa_token (the user may try the next code); an expired or unusable token clears it (start again).
 */
export async function finishMfa(request: Request): Promise<Response> {
  if (authMode() !== "chabi") return chabiOff();
  const token = await mfaToken();
  if (!token) return chabiProblem(new ChabiError(401, "invalid_mfa_token"), "Sign-in failed");

  const body = await readJson(request);
  const code = text(body.code).replace(/\s+/g, "");
  const challengeId = text(body.webauthnChallengeId);
  const credential = isRecord(body.credential) ? body.credential : undefined;
  if (!code && !(challengeId && credential)) return problemResponse(400, "Bad Request", "Send a code or a security key's answer.");

  try {
    const tokens: Tokens = await loginMfa(
      {
        mfaToken: token,
        ...(code ? { code } : { webauthnChallengeId: challengeId, webauthnCredential: credential }),
        deviceToken: await deviceToken(),
        rememberDevice: body.rememberDevice === true,
      },
      callerOf(request),
    );
    await saveTokens(tokens, isHttps(request));
    await clearMfaToken();
    return noContent();
  } catch (error) {
    if (error instanceof ChabiError && (error.code === "invalid_mfa_token" || error.code === "account_locked")) await clearMfaToken();
    return chabiProblem(error, "Sign-in failed");
  }
}

/** A challenge for the user's security keys at the MFA step: {challengeId, publicKey} for navigator.credentials.get. */
export async function startMfaWebAuthn(request: Request): Promise<Response> {
  if (authMode() !== "chabi") return chabiOff();
  const token = await mfaToken();
  if (!token) return chabiProblem(new ChabiError(401, "invalid_mfa_token"), "Sign-in failed");
  try {
    return Response.json(await beginMfaWebAuthn(token, callerOf(request)), { headers: { "cache-control": "no-store" } });
  } catch (error) {
    if (error instanceof ChabiError && error.code === "invalid_mfa_token") await clearMfaToken();
    return chabiProblem(error, "Security key sign-in failed");
  }
}

export async function startPasskey(request: Request): Promise<Response> {
  if (authMode() !== "chabi") return chabiOff();
  try {
    return Response.json(await beginPasskeyLogin(callerOf(request)), { headers: { "cache-control": "no-store" } });
  } catch (error) {
    return chabiProblem(error, "Passkey sign-in failed");
  }
}

export async function finishPasskey(request: Request): Promise<Response> {
  if (authMode() !== "chabi") return chabiOff();
  const body = await readJson(request);
  const challengeId = text(body.challengeId);
  if (!challengeId || !isRecord(body.credential)) return problemResponse(400, "Bad Request", "Send the challenge id and the passkey's answer.");
  try {
    const tokens = await finishPasskeyLogin(challengeId, body.credential, await deviceToken(), callerOf(request));
    await saveTokens(tokens, isHttps(request));
    return noContent();
  } catch (error) {
    return chabiProblem(error, "Passkey sign-in failed");
  }
}

/** Always 202, like Chabi: the answer never says whether the address has an account. */
export async function requestPasswordReset(request: Request): Promise<Response> {
  if (authMode() !== "chabi") return chabiOff();
  const email = text((await readJson(request)).email).trim();
  if (!email) return problemResponse(400, "Bad Request", "Send an email address.");
  try {
    await forgotPassword(email, callerOf(request));
    return new Response(null, { status: 202, headers: { "cache-control": "no-store" } });
  } catch (error) {
    return chabiProblem(error, "Could not send the email");
  }
}

export async function finishPasswordReset(request: Request): Promise<Response> {
  if (authMode() !== "chabi") return chabiOff();
  const body = await readJson(request);
  const token = text(body.token).trim();
  const password = text(body.password);
  if (!token || !password) return problemResponse(400, "Bad Request", "Send the token from the email and a new password.");
  try {
    await resetPassword(token, password, callerOf(request));
    return noContent();
  } catch (error) {
    return chabiProblem(error, "Password not changed");
  }
}

export async function requestVerificationEmail(request: Request): Promise<Response> {
  if (authMode() !== "chabi") return chabiOff();
  const email = text((await readJson(request)).email).trim();
  if (!email) return problemResponse(400, "Bad Request", "Send an email address.");
  try {
    await requestEmailVerification(email, callerOf(request));
    return new Response(null, { status: 202, headers: { "cache-control": "no-store" } });
  } catch (error) {
    return chabiProblem(error, "Could not send the email");
  }
}

export async function confirmVerificationEmail(request: Request): Promise<Response> {
  if (authMode() !== "chabi") return chabiOff();
  const token = text((await readJson(request)).token).trim();
  if (!token) return problemResponse(400, "Bad Request", "Send the token from the email.");
  try {
    await confirmEmail(token, callerOf(request));
    return noContent();
  } catch (error) {
    return chabiProblem(error, "Email not verified");
  }
}

async function readCredentials(request: Request) {
  const body = await readJson(request);
  const email = text(body.email).trim();
  const password = text(body.password);
  const name = text(body.name).trim();
  return email && password ? { email, password, name } : null;
}

async function readJson(request: Request): Promise<Record<string, unknown>> {
  try {
    const body: unknown = await request.json();
    return isRecord(body) ? body : {};
  } catch {
    return {};
  }
}

const text = (value: unknown) => (typeof value === "string" ? value : "");

function isRecord(value: unknown): value is Record<string, unknown> {
  return typeof value === "object" && value !== null && !Array.isArray(value);
}
