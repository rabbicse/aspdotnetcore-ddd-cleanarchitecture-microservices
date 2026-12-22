"use client";

import { useId, useState, type ComponentProps, type FormEvent, type ReactNode } from "react";
import { useIdentity } from "@/lib/client/identity";
import { get, post, remove } from "@/lib/client/session-api";
import { usePoll } from "@/lib/client/use-poll";
import { useWebAuthnSupported } from "@/lib/client/use-webauthn";
import { createCredential, describeWebAuthnError } from "@/lib/webauthn";
import { IdentityIcon, KeyIcon, ShieldIcon, SystemIcon, TerminalIcon } from "./icons";
import { Badge, Button, ErrorNotice, Field, Input, MoneyChip, Notice, PageHeader, Spinner, formatTime, type Tint } from "./ui";

/**
 * The account's security settings, all kept by Chabi (/api/account/… → /api/v1/users/me/…, lib/server/account.ts):
 * two-step sign-in with an authenticator app and recovery codes, security keys (a second step after the password),
 * passkeys (sign in without a password), the password, and the signed-in sessions.
 */

interface Envelope<T> {
  data: T;
}

interface Profile {
  email: string;
  name?: string;
  email_verified?: boolean;
}

interface MfaStatus {
  enabled: boolean;
  enabled_at?: string;
  recovery_codes_left: number;
  webauthn_credentials: number;
}

interface TotpSetup {
  secret: string;
  otpauth_uri: string;
  expires_in: number;
  qr_svg?: string;
}

interface Key {
  id: string;
  name: string;
  created_at: string;
  last_used_at?: string;
  backed_up: boolean;
}

interface ChabiSession {
  id: string;
  user_agent?: string;
  ip?: string;
  created_at: string;
  last_used_at?: string;
  revoked_at?: string;
}

interface Registration {
  registration_id: string;
  public_key: Record<string, unknown>;
}

const once = { until: () => true };

const load = async <T,>(path: string) => (await get<Envelope<T>>(path)).data;

export function SecurityScreen() {
  const mfa = usePoll("mfa", () => load<MfaStatus>("/api/account/mfa"), once);
  const profile = usePoll("profile", () => load<Profile>("/api/account/profile"), once);

  return (
    <>
      <PageHeader
        title="Security"
        description="How you sign in. Chabi, the platform's identity provider, keeps all of this; the wallet services only check the tokens it issues."
      />
      <div className="grid items-start gap-6 @[72rem]:grid-cols-2 @[140rem]:grid-cols-3 [&>*]:min-w-0">
        <ProfileSection profile={profile.data} error={profile.error} />
        <TotpSection status={mfa.data} error={mfa.error} onChanged={mfa.refresh} />
        <KeysSection mfaOn={mfa.data?.enabled ?? false} onChanged={mfa.refresh} />
        <PasskeysSection mfaOn={mfa.data?.enabled ?? false} />
        <PasswordSection />
        <SessionsSection />
      </div>
    </>
  );
}

/** A card that is a landmark region named by its title (the page has several password fields). */
function Section({ title, description, icon, tint, children }: { title: string; description?: ReactNode; icon: ComponentProps<typeof MoneyChip>["icon"]; tint: Tint; children: ReactNode }) {
  const id = useId();
  return (
    <section aria-labelledby={id} data-card className="card-shadow rounded-card bg-card p-5 sm:p-6">
      <div className="flex items-start gap-3.5">
        <MoneyChip tint={tint} icon={icon} />
        <div className="min-w-0 self-center">
          <h2 id={id} className="text-[1.1875rem] font-bold leading-tight tracking-tight">
            {title}
          </h2>
          {description && <p className="mt-1 max-w-[68ch] text-[0.9375rem] leading-relaxed text-fg-3">{description}</p>}
        </div>
      </div>
      <div className="mt-5">{children}</div>
    </section>
  );
}

/** One action at a time per form: busy, error, and the browser's WebAuthn errors in words. */
function useAction() {
  const [busy, setBusy] = useState<string | null>(null);
  const [error, setError] = useState<unknown>(null);
  async function run(name: string, action: () => Promise<void>) {
    setBusy(name);
    setError(null);
    try {
      await action();
    } catch (caught) {
      const browserError = describeWebAuthnError(caught);
      setError(browserError ? new Error(browserError) : caught);
    } finally {
      setBusy(null);
    }
  }
  return { busy, error, run, setError };
}

const value = (form: FormData, name: string) => String(form.get(name) ?? "");

function ProfileSection({ profile, error }: { profile: Profile | undefined; error: Error | undefined }) {
  const action = useAction();
  const [sent, setSent] = useState(false);
  return (
    <Section icon={IdentityIcon} tint="id" title="Account">
      {error && <ErrorNotice error={error} />}
      {!profile && !error && <Spinner label="Loading…" />}
      {profile && (
        <div className="flex flex-wrap items-center justify-between gap-3 text-sm">
          <p className="flex flex-wrap items-center gap-x-2.5 gap-y-1">
            <span className="text-fg-3">Email</span>
            <span className="font-medium">{profile.email}</span>
            {profile.email_verified ? <Badge tone="ok">Verified</Badge> : <Badge tone="warn">Not verified</Badge>}
          </p>
          {!profile.email_verified &&
            (sent ? (
              <span className="text-fg-3">A new link is on its way.</span>
            ) : (
              <Button
                variant="secondary"
                busy={action.busy === "send"}
                onClick={() =>
                  void action.run("send", async () => {
                    await post("/api/session/email/request", { email: profile.email });
                    setSent(true);
                  })
                }
              >
                Send verification email
              </Button>
            ))}
        </div>
      )}
      <div className="mt-3">
        <ErrorNotice error={action.error} />
      </div>
    </Section>
  );
}

function RecoveryCodes({ codes, onDone }: { codes: string[]; onDone: () => void }) {
  return (
    <div className="flex flex-col gap-3">
      <Notice tone="warn" title="Your recovery codes">
        Each one signs you in once if you lose your phone. They are shown only now: save them somewhere safe.
      </Notice>
      <ul aria-label="Recovery codes" className="grid grid-cols-2 gap-2 font-mono text-sm sm:grid-cols-3">
        {codes.map((code) => (
          <li key={code} className="rounded-ctl bg-raised px-3 py-2">
            {code}
          </li>
        ))}
      </ul>
      <div className="flex flex-wrap gap-2">
        <Button variant="secondary" onClick={() => void navigator.clipboard?.writeText(codes.join("\n"))}>
          Copy
        </Button>
        <Button onClick={onDone}>I have saved them</Button>
      </div>
    </div>
  );
}

function TotpSection({ status, error, onChanged }: { status: MfaStatus | undefined; error: Error | undefined; onChanged: () => void }) {
  const action = useAction();
  const [setup, setSetup] = useState<TotpSetup | null>(null);
  const [codes, setCodes] = useState<string[] | null>(null);

  function begin(event: FormEvent<HTMLFormElement>) {
    event.preventDefault();
    const password = value(new FormData(event.currentTarget), "password");
    void action.run("begin", async () => {
      setSetup((await post<Envelope<TotpSetup>>("/api/account/mfa/totp", { password })).data!.data);
    });
  }

  function confirm(event: FormEvent<HTMLFormElement>) {
    event.preventDefault();
    const code = value(new FormData(event.currentTarget), "code");
    void action.run("confirm", async () => {
      const answer = await post<Envelope<{ recovery_codes: string[] }>>("/api/account/mfa/totp/confirm", { mfa_code: code });
      setSetup(null);
      setCodes(answer.data!.data.recovery_codes);
      onChanged();
    });
  }

  function manage(event: FormEvent<HTMLFormElement>) {
    event.preventDefault();
    const form = new FormData(event.currentTarget);
    const submitter = (event.nativeEvent as SubmitEvent).submitter as HTMLButtonElement | null;
    const body = { password: value(form, "password"), mfa_code: value(form, "code") };
    if (submitter?.value === "disable") {
      void action.run("disable", async () => {
        await post("/api/account/mfa/disable", body);
        onChanged();
      });
    } else {
      void action.run("codes", async () => {
        setCodes((await post<Envelope<{ recovery_codes: string[] }>>("/api/account/mfa/recovery-codes", body)).data!.data.recovery_codes);
        onChanged();
      });
    }
  }

  return (
    <Section
      icon={ShieldIcon}
      tint="in"
      title="Two-step sign-in"
      description="After your password, a 6-digit code from an authenticator app (Google Authenticator, 1Password, Aegis, …), or a recovery code."
    >
      {error && <ErrorNotice error={error} />}
      {!status && !error && <Spinner label="Loading…" />}
      {codes ? (
        <RecoveryCodes codes={codes} onDone={() => setCodes(null)} />
      ) : status && !status.enabled ? (
        setup ? (
          <div className="flex flex-col gap-4">
            <p className="text-sm">Scan this code with your authenticator app, then type the 6-digit code it shows.</p>
            <div className="flex flex-wrap items-start gap-6">
              {setup.qr_svg && (
                // eslint-disable-next-line @next/next/no-img-element -- an inline SVG data URL, not a remote image
                <img
                  src={`data:image/svg+xml;utf8,${encodeURIComponent(setup.qr_svg)}`}
                  alt="QR code for your authenticator app"
                  width={176}
                  height={176}
                  className="rounded-ctl bg-qr-ground p-2"
                />
              )}
              <div className="flex min-w-0 flex-col gap-1 text-sm">
                <span className="text-fg-3">Or type this setup key:</span>
                <code aria-label="Setup key" className="break-all font-mono">
                  {setup.secret}
                </code>
                <span className="text-xs text-fg-3">Valid for {Math.round(setup.expires_in / 60)} minutes.</span>
              </div>
            </div>
            <form onSubmit={confirm} className="flex flex-wrap items-end gap-3">
              <div className="w-full sm:w-48">
                <Field label="Code from the app">
                  {(props) => <Input {...props} name="code" autoComplete="one-time-code" inputMode="numeric" pattern="[0-9]{6}" maxLength={6} required />}
                </Field>
              </div>
              <Button type="submit" busy={action.busy === "confirm"}>
                Turn on
              </Button>
              <Button type="button" variant="ghost" onClick={() => setSetup(null)}>
                Cancel
              </Button>
            </form>
          </div>
        ) : (
          <form onSubmit={begin} className="flex flex-wrap items-end gap-3">
            <Badge>Off</Badge>
            <div className="w-full sm:w-64">
              <Field label="Your password">{(props) => <Input {...props} name="password" type="password" autoComplete="current-password" required />}</Field>
            </div>
            <Button type="submit" busy={action.busy === "begin"}>
              Set up authenticator app
            </Button>
          </form>
        )
      ) : status?.enabled ? (
        <div className="flex flex-col gap-4">
          <p className="flex flex-wrap items-center gap-2 text-sm">
            <Badge tone="ok">On</Badge>
            {status.enabled_at && <span className="text-fg-3">since {formatTime(status.enabled_at)}</span>}
            <span aria-hidden="true" className="text-track">
              ·
            </span>
            <span>{status.recovery_codes_left} recovery codes left</span>
          </p>
          <form onSubmit={manage} className="flex flex-wrap items-end gap-3">
            <div className="w-full sm:w-56">
              <Field label="Your password">{(props) => <Input {...props} name="password" type="password" autoComplete="current-password" required />}</Field>
            </div>
            <div className="w-full sm:w-44">
              <Field label="Code">{(props) => <Input {...props} name="code" autoComplete="one-time-code" maxLength={32} required />}</Field>
            </div>
            <Button type="submit" value="codes" variant="secondary" busy={action.busy === "codes"}>
              New recovery codes
            </Button>
            <Button type="submit" value="disable" variant="danger" busy={action.busy === "disable"}>
              Turn off
            </Button>
          </form>
        </div>
      ) : null}
      <div className="mt-3">
        <ErrorNotice error={action.error} />
      </div>
    </Section>
  );
}

/** A list of security keys or passkeys with add and remove. */
function CredentialList({
  kind,
  listPath,
  startPath,
  confirmPath,
  removePath,
  needsCode,
  canAdd,
  cannotAdd,
  onChanged,
}: {
  kind: "security key" | "passkey";
  listPath: string;
  startPath: string;
  confirmPath: string;
  removePath: (id: string) => string;
  needsCode: boolean;
  canAdd: boolean;
  cannotAdd?: ReactNode;
  onChanged?: () => void;
}) {
  const supported = useWebAuthnSupported();
  const list = usePoll(listPath, () => load<Key[]>(listPath), once);
  const action = useAction();
  const [removing, setRemoving] = useState<string | null>(null);
  const label = kind === "passkey" ? "Passkey" : "Key";

  function add(event: FormEvent<HTMLFormElement>) {
    event.preventDefault();
    const formElement = event.currentTarget;
    const form = new FormData(formElement);
    const name = value(form, "name").trim() || (kind === "passkey" ? "Passkey" : "Security key");
    const body: Record<string, string> = { password: value(form, "password") };
    if (needsCode) body.mfa_code = value(form, "code");
    void action.run("add", async () => {
      const start = (await post<Envelope<Registration>>(startPath, body)).data!.data;
      const credential = await createCredential(start.public_key);
      await post(confirmPath, { registration_id: start.registration_id, name, credential });
      formElement.reset();
      list.refresh();
      onChanged?.();
    });
  }

  function confirmRemove(event: FormEvent<HTMLFormElement>, id: string) {
    event.preventDefault();
    const password = value(new FormData(event.currentTarget), "password");
    void action.run(`remove:${id}`, async () => {
      await post(removePath(id), { password });
      setRemoving(null);
      list.refresh();
      onChanged?.();
    });
  }

  const keys = list.data ?? [];
  return (
    <div className="flex flex-col gap-4">
      {list.loading && <Spinner label="Loading…" />}
      {list.error && <ErrorNotice error={list.error} />}
      {list.data && keys.length === 0 && <p className="text-sm text-fg-3">None yet.</p>}
      {keys.length > 0 && (
        <ul aria-label={kind === "passkey" ? "Your passkeys" : "Your security keys"} className="divide-y divide-rule">
          {keys.map((key) => (
            <li key={key.id} className="flex flex-col gap-2 py-3">
              <div className="flex flex-wrap items-center justify-between gap-2 text-sm">
                <span>
                  <span className="font-medium">{key.name}</span>{" "}
                  <span className="text-fg-3">
                    added {formatTime(key.created_at)}
                    {key.last_used_at ? `, last used ${formatTime(key.last_used_at)}` : ", never used"}
                    {key.backed_up ? ", synced" : ""}
                  </span>
                </span>
                {removing !== key.id && (
                  <Button variant="ghost" onClick={() => setRemoving(key.id)}>
                    Remove {key.name}
                  </Button>
                )}
              </div>
              {removing === key.id && (
                <form onSubmit={(event) => confirmRemove(event, key.id)} className="flex flex-wrap items-end gap-3">
                  <div className="w-full sm:w-56">
                    <Field label="Your password">{(props) => <Input {...props} name="password" type="password" autoComplete="current-password" required />}</Field>
                  </div>
                  <Button type="submit" variant="danger" busy={action.busy === `remove:${key.id}`}>
                    Confirm removal
                  </Button>
                  <Button type="button" variant="ghost" onClick={() => setRemoving(null)}>
                    Cancel
                  </Button>
                </form>
              )}
            </li>
          ))}
        </ul>
      )}
      {!supported ? (
        <Notice>This browser has no WebAuthn support.</Notice>
      ) : !canAdd ? (
        cannotAdd
      ) : (
        <form onSubmit={add} className="flex flex-wrap items-end gap-3">
          <div className="w-full sm:w-44">
            <Field label={`${label} name`}>{(props) => <Input {...props} name="name" maxLength={64} placeholder={kind === "passkey" ? "Laptop" : "Office key"} />}</Field>
          </div>
          <div className="w-full sm:w-56">
            <Field label="Your password">{(props) => <Input {...props} name="password" type="password" autoComplete="current-password" required />}</Field>
          </div>
          {needsCode && (
            <div className="w-full sm:w-40">
              <Field label="Code">{(props) => <Input {...props} name="code" autoComplete="one-time-code" maxLength={32} required />}</Field>
            </div>
          )}
          <Button type="submit" busy={action.busy === "add"}>
            Add {kind}
          </Button>
        </form>
      )}
      <ErrorNotice error={action.error} />
    </div>
  );
}

function KeysSection({ mfaOn, onChanged }: { mfaOn: boolean; onChanged: () => void }) {
  return (
    <Section icon={KeyIcon} tint="out" title="Security keys" description="A second step after your password, instead of a code: a USB or NFC key, or this device.">
      <CredentialList
        kind="security key"
        listPath="/api/account/mfa/webauthn"
        startPath="/api/account/mfa/webauthn"
        confirmPath="/api/account/mfa/webauthn/confirm"
        removePath={(id) => `/api/account/mfa/webauthn/${encodeURIComponent(id)}/remove`}
        needsCode
        canAdd={mfaOn}
        cannotAdd={<Notice>Turn on two-step sign-in with an authenticator app first: security keys belong to it.</Notice>}
        onChanged={onChanged}
      />
    </Section>
  );
}

function PasskeysSection({ mfaOn }: { mfaOn: boolean }) {
  return (
    <Section
      icon={IdentityIcon}
      tint="id"
      title="Passkeys"
      description="Sign in without a password: your device unlocks the passkey with a PIN, fingerprint or face. A password reset removes them."
    >
      <CredentialList
        kind="passkey"
        listPath="/api/account/passkeys"
        startPath="/api/account/passkeys"
        confirmPath="/api/account/passkeys/confirm"
        removePath={(id) => `/api/account/passkeys/${encodeURIComponent(id)}/remove`}
        needsCode={mfaOn}
        canAdd
      />
    </Section>
  );
}

function PasswordSection() {
  const action = useAction();
  const [done, setDone] = useState(false);

  function change(event: FormEvent<HTMLFormElement>) {
    event.preventDefault();
    const formElement = event.currentTarget;
    const form = new FormData(formElement);
    void action.run("change", async () => {
      await post("/api/account/password", { current_password: value(form, "current"), new_password: value(form, "next") });
      formElement.reset();
      setDone(true);
    });
  }

  return (
    <Section icon={TerminalIcon} tint="bank" title="Password" description="Changing it signs out every other device; this one stays signed in.">
      <form onSubmit={change} className="flex flex-wrap items-end gap-3" onChange={() => setDone(false)}>
        <div className="w-full sm:w-56">
          <Field label="Current password">{(props) => <Input {...props} name="current" type="password" autoComplete="current-password" required />}</Field>
        </div>
        <div className="w-full sm:w-56">
          <Field label="New password">{(props) => <Input {...props} name="next" type="password" autoComplete="new-password" minLength={8} required />}</Field>
        </div>
        <Button type="submit" busy={action.busy === "change"}>
          Change password
        </Button>
      </form>
      <div className="mt-3 flex flex-col gap-3">
        {done && <Notice tone="ok">Password changed.</Notice>}
        <ErrorNotice error={action.error} />
      </div>
    </Section>
  );
}

function SessionsSection() {
  const identity = useIdentity();
  const sessions = usePoll("sessions", () => load<ChabiSession[]>("/api/account/sessions"), once);
  const action = useAction();
  const active = (sessions.data ?? []).filter((session) => !session.revoked_at);

  function signOut(session: ChabiSession) {
    const current = session.id === identity.user?.sessionId;
    void action.run(session.id, async () => {
      if (current) {
        await identity.signOut();
        // eslint-disable-next-line @next/next/no-location-assign-relative-destination -- a full reload drops the cached signed-in pages
        window.location.assign("/sign-in");
        return;
      }
      await remove(`/api/account/sessions/${encodeURIComponent(session.id)}`);
      sessions.refresh();
    });
  }

  return (
    <Section icon={SystemIcon} tint="none" title="Signed-in devices" description="Every session open on your account. Signing one out ends it at its next refresh (within 15 minutes).">
      {sessions.loading && <Spinner label="Loading…" />}
      {sessions.error && <ErrorNotice error={sessions.error} />}
      {active.length > 0 && (
        <ul aria-label="Sessions" className="divide-y divide-rule">
          {active.map((session) => (
            <li key={session.id} className="flex flex-wrap items-center justify-between gap-2 py-3 text-sm">
              <span className="min-w-0">
                <span className="font-medium">{describeAgent(session.user_agent)}</span>{" "}
                {session.id === identity.user?.sessionId && <Badge tone="accent">This browser</Badge>}
                <span className="block text-fg-3">
                  Signed in {formatTime(session.created_at)}
                  {session.last_used_at ? `, last active ${formatTime(session.last_used_at)}` : ""}
                </span>
              </span>
              <Button variant="secondary" busy={action.busy === session.id} onClick={() => signOut(session)}>
                Sign out
              </Button>
            </li>
          ))}
        </ul>
      )}
      <ErrorNotice error={action.error} />
    </Section>
  );
}

/** "Chrome on Windows" from a user agent, roughly; the raw string otherwise. */
export function describeAgent(agent: string | undefined): string {
  if (!agent) return "Unknown device";
  const browser = /Edg\//.test(agent)
    ? "Edge"
    : /Firefox\//.test(agent)
      ? "Firefox"
      : /Chrome\//.test(agent)
        ? "Chrome"
        : /Safari\//.test(agent)
          ? "Safari"
          : null;
  const os = /Windows/.test(agent)
    ? "Windows"
    : /Android/.test(agent)
      ? "Android"
      : /iPhone|iPad/.test(agent)
        ? "iOS"
        : /Mac OS X/.test(agent)
          ? "macOS"
          : /Linux/.test(agent)
            ? "Linux"
            : null;
  if (browser && os) return `${browser} on ${os}`;
  return browser ?? os ?? agent.slice(0, 60);
}
