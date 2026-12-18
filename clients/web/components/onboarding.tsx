"use client";

import Link from "next/link";
import { useState, type FormEvent } from "react";
import { api } from "@/lib/api";
import type { Customer, NewCustomer } from "@/lib/api/kyc";
import { useCustomer } from "@/lib/client/hooks";
import { useIdentity } from "@/lib/client/identity";
import { kycSaga } from "@/lib/saga";
import { ArrivalBoard } from "./arrival-board";
import { DocumentUpload } from "./document-upload";
import { ChevronDownIcon } from "./icons";
import { SagaLine } from "./saga-line";
import { Button, Card, ErrorNotice, Field, Input, Notice, PageHeader, ShortId, Spinner, StatusBadge, cx, formatTime } from "./ui";

export function Onboarding() {
  const identity = useIdentity();

  if (!identity.ready) return <Spinner label="Loading…" />;
  if (identity.mode === "chabi" && !identity.user) {
    return (
      <Card>
        <p className="text-sm">
          <Link href="/sign-in" className="font-semibold text-porcelain underline decoration-porcelain-3 underline-offset-4 hover:decoration-porcelain">
            Sign in
          </Link>{" "}
          to register.
        </p>
      </Card>
    );
  }

  return (
    <>
      <PageHeader
        title="Onboarding"
        description="Register with KYC. Screening checks your name against its sanctions list; once you are verified, a wallet opens for you."
      >
        {identity.mode === "none" && identity.customerId && (
          <Button variant="secondary" onClick={() => identity.selectCustomer(null)}>
            Register another customer
          </Button>
        )}
      </PageHeader>
      {identity.customerId ? <CustomerStatus customerId={identity.customerId} /> : <RegistrationForm />}
    </>
  );
}

function RegistrationForm() {
  const identity = useIdentity();
  const [busy, setBusy] = useState(false);
  const [error, setError] = useState<unknown>(null);
  const today = new Date().toISOString().slice(0, 10);

  async function submit(event: FormEvent<HTMLFormElement>) {
    event.preventDefault();
    const form = new FormData(event.currentTarget);
    const value = (name: string) => String(form.get(name) ?? "").trim();
    const address = {
      street: value("street"),
      city: value("city"),
      state: value("state"),
      country: value("country"),
      zipCode: value("zipCode"),
    };
    const customer: NewCustomer = {
      firstName: value("firstName"),
      lastName: value("lastName"),
      dob: value("dob"),
      ...(Object.values(address).some(Boolean) ? { customerAddress: address } : {}),
    };

    setBusy(true);
    setError(null);
    try {
      const id = await api.kyc.createCustomer(customer);
      identity.rememberCustomer({ id, name: `${customer.firstName} ${customer.lastName}` });
    } catch (caught) {
      setError(caught);
    } finally {
      setBusy(false);
    }
  }

  return (
    <Card title="Your details">
      <form onSubmit={submit} className="grid gap-5 sm:grid-cols-2">
        <Field label="First name">{(props) => <Input {...props} name="firstName" autoComplete="given-name" maxLength={100} required />}</Field>
        <Field label="Last name">{(props) => <Input {...props} name="lastName" autoComplete="family-name" maxLength={100} required />}</Field>
        <Field label="Date of birth">
          {(props) => <Input {...props} name="dob" type="date" min="1900-01-01" max={today} autoComplete="bday" required />}
        </Field>
        <div className="sm:col-span-2">
          <details className="group rounded-lg border border-rule bg-midnight px-4 py-3">
            <summary className="flex cursor-pointer list-none items-center justify-between rounded text-sm font-semibold [&::-webkit-details-marker]:hidden">
              Address (optional)
              <ChevronDownIcon className="size-4 text-porcelain-2 transition-transform duration-150 group-open:rotate-180" />
            </summary>
            <div className="mt-4 grid gap-4 sm:grid-cols-2">
              <Field label="Street">{(props) => <Input {...props} name="street" autoComplete="street-address" maxLength={200} />}</Field>
              <Field label="City">{(props) => <Input {...props} name="city" autoComplete="address-level2" maxLength={200} />}</Field>
              <Field label="State / division">{(props) => <Input {...props} name="state" autoComplete="address-level1" maxLength={200} />}</Field>
              <Field label="Postcode">{(props) => <Input {...props} name="zipCode" autoComplete="postal-code" maxLength={200} />}</Field>
              <Field label="Country">{(props) => <Input {...props} name="country" autoComplete="country-name" maxLength={200} />}</Field>
            </div>
          </details>
        </div>
        <div className="sm:col-span-2">
          <Notice title="Try the rejection path">
            Screening flags the fictional names on its seeded sanctions list. Register with one of them to watch KYC reject the
            customer.
          </Notice>
        </div>
        <div className="sm:col-span-2">
          <ErrorNotice error={error} />
        </div>
        <div className="sm:col-span-2">
          <Button type="submit" busy={busy}>
            Register
          </Button>
        </div>
      </form>
    </Card>
  );
}

function CustomerStatus({ customerId }: { customerId: string }) {
  const { data: customer, error, loading, refresh } = useCustomer(customerId);

  if (loading) return <Spinner label="Loading your KYC record…" />;

  // At the terminus the decision owns the card: the arrival board is its body, with no section title over it (the
  // heading stays for assistive technology), and a refusal draws the card's hairline scarlet.
  if (customer && (customer.status === "Verified" || customer.status === "Rejected")) {
    const rejected = customer.status === "Rejected";
    return (
      <div className="grid gap-6 [&>*]:min-w-0">
        <section data-card aria-labelledby="kyc-status-title" className={cx("rounded-xl border bg-panel p-5 sm:p-7", rejected ? "border-alert" : "border-rule")}>
          <h2 id="kyc-status-title" className="sr-only">
            KYC status
          </h2>
          {rejected ? (
            <ArrivalBoard
              role="alert"
              saga={kycSaga("Rejected")}
              headline="Rejected"
              detail={customer.rejectionReason ? `Reason: ${customer.rejectionReason}` : "KYC rejected this registration."}
            />
          ) : (
            <ArrivalBoard
              saga={kycSaga("Verified")}
              headline="Verified"
              detail={
                <>
                  Screening cleared your name and KYC verified you. Your wallet opens in a moment.{" "}
                  <Link href="/wallet" className="font-semibold text-porcelain underline decoration-porcelain-3 underline-offset-4 hover:decoration-porcelain">
                    Go to your wallet
                  </Link>
                </>
              }
            />
          )}
          <div className="mt-6 border-t border-rule pt-5">
            <StatusDetails customer={customer} />
          </div>
          {error && (
            <div className="mt-4">
              <ErrorNotice error={error} />
            </div>
          )}
        </section>
        <DocumentUpload customer={customer} onUploaded={refresh} />
      </div>
    );
  }

  return (
    <div className="grid gap-6 [&>*]:min-w-0">
      <Card title="KYC status" actions={customer && <StatusBadge status={customer.status} />}>
        {(customer === null || customer?.status === "Pending") && <SagaLine saga={kycSaga(customer?.status ?? null)} className="mb-6 max-w-2xl" />}
        {customer === null && (
          <Notice title="Registered">
            <span className="inline-flex items-center gap-2">
              <Spinner /> Your record is on its way to the read side; this takes a moment.
            </span>
          </Notice>
        )}
        {customer && <StatusDetails customer={customer} />}
        {error && (
          <div className="mt-4">
            <ErrorNotice error={error} />
          </div>
        )}
      </Card>
      {customer && <DocumentUpload customer={customer} onUploaded={refresh} />}
    </div>
  );
}

function StatusDetails({ customer }: { customer: Customer }) {
  return (
    <div className="grid gap-6 [&>*]:min-w-0">
      <dl className="grid grid-cols-[max-content_1fr] gap-x-8 gap-y-2.5 text-sm">
        <dt className="text-porcelain-3">Name</dt>
        <dd className="font-bold">{customer.fullName}</dd>
        <dt className="text-porcelain-3">Customer id</dt>
        <dd>
          <code className="break-all font-mono text-[0.8125rem] text-porcelain-2">{customer.id}</code>
        </dd>
      </dl>
      {customer.status === "Pending" && (
        <Notice tone="warn" title="Being screened">
          <span className="inline-flex flex-wrap items-center gap-2">
            <Spinner /> Screening is checking your name. If Screening is not running, verify the customer on the{" "}
            <Link href="/operator" className="underline">
              operator page
            </Link>
            .
          </span>
        </Notice>
      )}
      {customer.documents && customer.documents.length > 0 && (
        <div>
          <h3 className="signage mb-2 text-[0.75rem] font-bold text-porcelain-2">Documents</h3>
          <ul className="divide-y divide-rule rounded-lg border border-rule bg-midnight text-sm">
            {customer.documents.map((document) => (
              <li key={document.documentId} className="flex flex-wrap items-center justify-between gap-2 px-3 py-2">
                <span>{document.kind}</span>
                <span className="text-porcelain-3">
                  {document.contentType} · {Math.ceil(document.size / 1024)} KB · {formatTime(document.uploadedAt)}
                </span>
                <ShortId value={document.documentId} />
              </li>
            ))}
          </ul>
        </div>
      )}
    </div>
  );
}
