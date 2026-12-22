"use client";

import { useState, type FormEvent } from "react";
import { api } from "@/lib/api";
import type { Customer } from "@/lib/api/kyc";
import { isOperator, useIdentity } from "@/lib/client/identity";
import { usePoll } from "@/lib/client/use-poll";
import { kycSaga } from "@/lib/saga";
import { OperatorIcon, RefreshIcon } from "./icons";
import { SagaLine } from "./saga-line";
import { Button, Card, ErrorNotice, Input, Notice, PageHeader, ShortId, Spinner, StatusBadge } from "./ui";

const pageSize = 20;

/**
 * Back office (demo): every KYC customer, with KYC's manual verify and reject. Useful when Screening is not running.
 * With Chabi on, this needs a token with the operator role (kyc:read, kyc:review); others see a notice and no list
 * (proxy.ts also sends them away before the page renders).
 */
export function OperatorScreen() {
  const identity = useIdentity();
  if (identity.mode === "chabi" && !isOperator(identity)) {
    return (
      <>
        <PageHeader title="Operator" description="The back office: KYC review of every customer." />
        {identity.ready ? (
          <Notice tone="warn" title="Operators only">
            This page needs KYC&apos;s operator permissions (kyc:read or kyc:review). Give your user the operator role in Chabi, then
            sign in again.
          </Notice>
        ) : (
          <Spinner label="Loading…" />
        )}
      </>
    );
  }
  return <OperatorConsole />;
}

function OperatorConsole() {
  const identity = useIdentity();
  const [page, setPage] = useState(1);
  const customers = usePoll(`customers:${page}`, () => api.kyc.listCustomers(page, pageSize), { intervalMs: 5000 });
  const pages = customers.data ? Math.max(1, Math.ceil(customers.data.total / pageSize)) : 1;

  return (
    <>
      <PageHeader
        title="Operator"
        description="All KYC customers. Verify or reject a pending customer by hand, as Screening would. Changes show here a moment later (the list is a read model)."
      />
      {identity.mode === "chabi" && !identity.user?.permissions.includes("kyc:review") && (
        <div className="mb-6">
          <Notice tone="warn" title="Operator permissions needed">
            Your token has no kyc:read / kyc:review permission. Give your user the operator role in Chabi, then sign in again.
          </Notice>
        </div>
      )}
      <Card
        title={customers.data ? `${customers.data.total} customers` : "Customers"}
        tint="none"
        icon={OperatorIcon}
        actions={
          <Button variant="secondary" onClick={customers.refresh}>
            <RefreshIcon className="size-4" />
            Refresh
          </Button>
        }
      >
        {customers.loading && <Spinner label="Loading customers…" />}
        {customers.error && <ErrorNotice error={customers.error} />}
        {customers.data && customers.data.items.length === 0 && <p className="text-sm text-fg-3">No customers on this page.</p>}
        {customers.data && customers.data.items.length > 0 && (
          <ul className="divide-y divide-rule">
            {customers.data.items.map((customer) => (
              <CustomerRow key={customer.id} customer={customer} onChanged={customers.refresh} />
            ))}
          </ul>
        )}
        <nav aria-label="Pages" className="mt-4 flex items-center justify-between gap-3 text-sm">
          <Button variant="secondary" disabled={page <= 1} onClick={() => setPage(page - 1)}>
            Previous
          </Button>
          <span className="text-fg-3">
            Page {page} of {pages}
          </span>
          <Button variant="secondary" disabled={page >= pages} onClick={() => setPage(page + 1)}>
            Next
          </Button>
        </nav>
      </Card>
    </>
  );
}

function CustomerRow({ customer, onChanged }: { customer: Customer; onChanged: () => void }) {
  const identity = useIdentity();
  const [busy, setBusy] = useState<"verify" | "reject" | null>(null);
  const [rejecting, setRejecting] = useState(false);
  const [error, setError] = useState<unknown>(null);
  const [requested, setRequested] = useState<string | null>(null);

  async function act(action: "verify" | "reject", reason = "") {
    setBusy(action);
    setError(null);
    try {
      if (action === "verify") await api.kyc.verify(customer.id);
      else await api.kyc.reject(customer.id, reason);
      setRequested(action === "verify" ? "Verified" : "Rejected");
      setRejecting(false);
      // The list is a projection: give it a moment before reloading.
      setTimeout(onChanged, 1500);
    } catch (caught) {
      setError(caught);
    } finally {
      setBusy(null);
    }
  }

  function submitReject(event: FormEvent<HTMLFormElement>) {
    event.preventDefault();
    const reason = String(new FormData(event.currentTarget).get("reason") ?? "").trim();
    if (reason) void act("reject", reason);
  }

  const pending = customer.status === "Pending" && !requested;
  const actingAs = identity.customerId === customer.id;

  return (
    <li className="grid gap-3 py-3.5">
      <div className="flex flex-wrap items-center gap-x-4 gap-y-2">
        <div className="min-w-40 flex-1">
          <p className="font-bold">{customer.fullName}</p>
          <ShortId value={customer.id} />
        </div>
        <SagaLine saga={kycSaga(customer.status)} size="compact" className="hidden sm:block" />
        <span className="w-28">
          <StatusBadge status={requested ?? customer.status} />
        </span>
        <div className="flex flex-wrap gap-2">
          {pending && (
            <>
              <Button busy={busy === "verify"} disabled={busy !== null} onClick={() => act("verify")}>
                Verify
              </Button>
              <Button variant="danger" disabled={busy !== null} onClick={() => setRejecting(!rejecting)} aria-expanded={rejecting}>
                Reject…
              </Button>
            </>
          )}
          {identity.mode === "none" && (
            <Button
              variant="ghost"
              disabled={actingAs}
              onClick={() => identity.rememberCustomer({ id: customer.id, name: customer.fullName })}
            >
              {actingAs ? "Acting as" : "Act as"}
            </Button>
          )}
        </div>
      </div>
      {rejecting && (
        <form onSubmit={submitReject} className="flex flex-wrap gap-2">
          <label htmlFor={`reason-${customer.id}`} className="sr-only">
            Reason for rejecting {customer.fullName}
          </label>
          <Input
            id={`reason-${customer.id}`}
            name="reason"
            placeholder="Reason, e.g. Documents do not match"
            maxLength={500}
            required
            className="max-w-md flex-1"
          />
          <Button type="submit" variant="danger" busy={busy === "reject"}>
            Reject
          </Button>
        </form>
      )}
      <ErrorNotice error={error} />
    </li>
  );
}
