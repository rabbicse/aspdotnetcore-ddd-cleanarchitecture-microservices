"use client";

import { api } from "@/lib/api";
import { customerAddress } from "@/lib/api/sandbox";
import { usePoll } from "@/lib/client/use-poll";
import { CustomerGate } from "./customer-gate";
import { Button, Card, ErrorNotice, PageHeader, Spinner, formatTime } from "./ui";

export function NotificationsScreen() {
  return (
    <>
      <PageHeader
        title="Notifications"
        description="Emails the Notification service sent you, read from the local message sandbox. Notification never sees your name: it writes to an address made from your customer id."
      />
      <CustomerGate>{(customerId) => <Inbox customerId={customerId} />}</CustomerGate>
    </>
  );
}

function Inbox({ customerId }: { customerId: string }) {
  const address = customerAddress(customerId);
  const messages = usePoll(`messages:${address}`, () => api.sandbox.listMessages(address), { intervalMs: 10_000 });

  return (
    <Card
      title={<span className="break-all font-mono text-sm font-normal text-muted">{address}</span>}
      actions={
        <Button variant="secondary" onClick={messages.refresh}>
          Refresh
        </Button>
      }
    >
      {messages.loading && <Spinner label="Loading messages…" />}
      {messages.error && <ErrorNotice error={messages.error} />}
      {messages.data && messages.data.length === 0 && (
        <p className="text-sm text-muted">No messages yet. A welcome email arrives when your wallet opens.</p>
      )}
      {messages.data && messages.data.length > 0 && (
        <ul className="grid gap-3">
          {messages.data.map((message) => (
            <li key={message.id} className="rounded-lg border border-border p-4">
              <div className="flex flex-wrap items-baseline justify-between gap-2">
                <h3 className="font-medium">{message.subject}</h3>
                <time className="text-xs text-muted" dateTime={message.sentAt ?? undefined}>
                  {formatTime(message.sentAt)}
                </time>
              </div>
              {message.body && <p className="mt-2 whitespace-pre-line text-sm text-muted">{message.body}</p>}
            </li>
          ))}
        </ul>
      )}
    </Card>
  );
}
