"use client";

import { api } from "@/lib/api";
import { customerAddress } from "@/lib/api/sandbox";
import { usePoll } from "@/lib/client/use-poll";
import { CustomerGate } from "./customer-gate";
import { InboxIcon, RefreshIcon } from "./icons";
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
      title={<span className="break-all font-mono text-[0.8125rem] font-normal normal-case tracking-normal text-porcelain-2">{address}</span>}
      actions={
        <Button variant="secondary" onClick={messages.refresh}>
          <RefreshIcon className="size-4" />
          Refresh
        </Button>
      }
    >
      {messages.loading && <Spinner label="Loading messages…" />}
      {messages.error && <ErrorNotice error={messages.error} />}
      {messages.data && messages.data.length === 0 && (
        <p className="py-2 text-sm text-porcelain-3">No messages yet. A welcome email arrives when your wallet opens.</p>
      )}
      {messages.data && messages.data.length > 0 && (
        <ul aria-label="Messages" className="divide-y divide-rule">
          {messages.data.map((message) => (
            <li key={message.id} className="grid grid-cols-[auto_minmax(0,1fr)] gap-x-4 py-4">
              <span aria-hidden className="mt-1.5 grid size-8 place-items-center rounded-full border border-rule-strong text-porcelain-2">
                <InboxIcon className="size-4" />
              </span>
              <div className="min-w-0">
                <div className="flex flex-wrap items-baseline justify-between gap-x-4 gap-y-1">
                  <h3 className="font-bold leading-snug">{message.subject}</h3>
                  <time className="text-[0.8125rem] tabular-nums text-porcelain-3" dateTime={message.sentAt ?? undefined}>
                    {formatTime(message.sentAt)}
                  </time>
                </div>
                {message.body && <p className="mt-1.5 max-w-[72ch] whitespace-pre-line text-sm leading-relaxed text-porcelain-2">{message.body}</p>}
              </div>
            </li>
          ))}
        </ul>
      )}
    </Card>
  );
}
