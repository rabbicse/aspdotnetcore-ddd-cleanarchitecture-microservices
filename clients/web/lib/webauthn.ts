/**
 * WebAuthn in the browser: Chabi sends `PublicKeyCredentialCreationOptions` / `…RequestOptions` as JSON with binary
 * fields in base64url (no padding), and wants the browser's answer in the `PublicKeyCredential.toJSON()` form. Newer
 * browsers have `parseCreationOptionsFromJSON` and `toJSON`; these helpers do the same by hand, so older ones work
 * too and the conversion is unit tested. Nothing here is secret: the private key never leaves the authenticator.
 */

type Json = Record<string, unknown>;

export function base64UrlToBytes(value: string): Uint8Array<ArrayBuffer> {
  const base64 = value.replace(/-/g, "+").replace(/_/g, "/");
  const padded = base64 + "=".repeat((4 - (base64.length % 4)) % 4);
  const binary = atob(padded);
  const bytes = new Uint8Array(binary.length);
  for (let index = 0; index < binary.length; index++) bytes[index] = binary.charCodeAt(index);
  return bytes;
}

export function bytesToBase64Url(value: ArrayBuffer | ArrayBufferView): string {
  const bytes = value instanceof ArrayBuffer ? new Uint8Array(value) : new Uint8Array(value.buffer, value.byteOffset, value.byteLength);
  let binary = "";
  for (const byte of bytes) binary += String.fromCharCode(byte);
  return btoa(binary).replace(/\+/g, "-").replace(/\//g, "_").replace(/=+$/, "");
}

function descriptors(value: unknown): PublicKeyCredentialDescriptor[] {
  if (!Array.isArray(value)) return [];
  return value
    .filter((item): item is Json => typeof item === "object" && item !== null && typeof (item as Json).id === "string")
    .map((item) => ({
      type: "public-key" as const,
      id: base64UrlToBytes(item.id as string),
      ...(Array.isArray(item.transports) ? { transports: item.transports as AuthenticatorTransport[] } : {}),
    }));
}

/** Chabi's creation options (adding a security key or a passkey) → what `navigator.credentials.create` takes. */
export function toCreationOptions(json: Json): PublicKeyCredentialCreationOptions {
  const user = (json.user ?? {}) as Json;
  return {
    ...(json as unknown as PublicKeyCredentialCreationOptions),
    challenge: base64UrlToBytes(String(json.challenge ?? "")),
    user: { id: base64UrlToBytes(String(user.id ?? "")), name: String(user.name ?? ""), displayName: String(user.displayName ?? "") },
    excludeCredentials: descriptors(json.excludeCredentials),
  };
}

/** Chabi's request options (signing in with a key or a passkey) → what `navigator.credentials.get` takes. */
export function toRequestOptions(json: Json): PublicKeyCredentialRequestOptions {
  return {
    ...(json as unknown as PublicKeyCredentialRequestOptions),
    challenge: base64UrlToBytes(String(json.challenge ?? "")),
    allowCredentials: descriptors(json.allowCredentials),
  };
}

/** The parts of a `PublicKeyCredential` these helpers read (so tests can pass a plain object). */
export interface CredentialLike {
  id: string;
  rawId: ArrayBuffer;
  type: string;
  authenticatorAttachment?: string | null;
  response: {
    clientDataJSON: ArrayBuffer;
    attestationObject?: ArrayBuffer;
    getTransports?: () => string[];
    authenticatorData?: ArrayBuffer;
    signature?: ArrayBuffer;
    userHandle?: ArrayBuffer | null;
  };
  getClientExtensionResults?: () => AuthenticationExtensionsClientOutputs;
}

/** The browser's answer in `toJSON()` form, as Chabi expects it (registration or assertion). */
export function credentialToJson(credential: CredentialLike): Json {
  const { response } = credential;
  const body: Json = { clientDataJSON: bytesToBase64Url(response.clientDataJSON) };
  if (response.attestationObject) {
    body.attestationObject = bytesToBase64Url(response.attestationObject);
    const transports = response.getTransports?.();
    if (transports) body.transports = transports;
  }
  if (response.authenticatorData) body.authenticatorData = bytesToBase64Url(response.authenticatorData);
  if (response.signature) body.signature = bytesToBase64Url(response.signature);
  if (response.userHandle) body.userHandle = bytesToBase64Url(response.userHandle);

  // Only plain JSON extension results; credProps.rk tells Chabi whether a passkey is discoverable.
  const extensions = credential.getClientExtensionResults?.() ?? {};
  const clientExtensionResults: Json = {};
  if (extensions.credProps) clientExtensionResults.credProps = { ...extensions.credProps };

  return {
    id: credential.id,
    rawId: bytesToBase64Url(credential.rawId),
    type: credential.type,
    ...(credential.authenticatorAttachment ? { authenticatorAttachment: credential.authenticatorAttachment } : {}),
    response: body,
    clientExtensionResults,
  };
}

/** Whether this browser can use security keys and passkeys at all. */
export function webAuthnSupported(): boolean {
  return typeof window !== "undefined" && typeof window.PublicKeyCredential === "function" && !!navigator.credentials;
}

/** Asks the authenticator to create a credential and returns its answer for Chabi. */
export async function createCredential(options: Json): Promise<Json> {
  const credential = await navigator.credentials.create({ publicKey: toCreationOptions(options) });
  if (!credential) throw new Error("No credential was created.");
  return credentialToJson(credential as unknown as CredentialLike);
}

/** Asks the authenticator to sign Chabi's challenge and returns its answer for Chabi. */
export async function getCredential(options: Json): Promise<Json> {
  const credential = await navigator.credentials.get({ publicKey: toRequestOptions(options) });
  if (!credential) throw new Error("No credential was chosen.");
  return credentialToJson(credential as unknown as CredentialLike);
}

/** A message for the browser's own WebAuthn errors (cancelled, timed out, not allowed). */
export function describeWebAuthnError(error: unknown): string | null {
  if (error instanceof DOMException) {
    if (error.name === "NotAllowedError") return "The request was cancelled or timed out.";
    if (error.name === "InvalidStateError") return "This authenticator is already registered.";
    if (error.name === "SecurityError") return "This page's address is not allowed for security keys (webauthn_origins).";
    return error.message;
  }
  return null;
}
