"use client";

import { api } from "@/lib/api";
import { customerAddress } from "@/lib/api/sandbox";
import { usePoll } from "@/lib/client/use-poll";
import { CustomerGate } from "./customer-gate";
import { InboxIcon, RefreshIcon } from "./icons";
import { Button, Card, ErrorNotice, MoneyChip, PageHeader, Spinner, formatTime, type Tint } from "./ui";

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

/** The colour of what an email is about, read from its subject; anything else stays neutral. */
function subjectTint(subject: string): Tint {
  if (/could not|declin|reject|fail/i.test(subject)) return "alert";
  if (/withdraw|bank/i.test(subject)) return "bank";
  if (/top-?up|received|added/i.test(subject)) return "in";
  if (/sent|transfer/i.test(subject)) return "out";
  if (/verif|welcome|wallet is/i.test(subject)) return "id";
  return "none";
}

function Inbox({ customerId }: { customerId: string }) {
  const address = customerAddress(customerId);
  const messages = usePoll(`messages:${address}`, () => api.sandbox.listMessages(address), { intervalMs: 10_000 });

  return (
    <Card
      title={<span className="break-all font-mono text-[0.875rem] font-normal tracking-normal text-fg-2">{address}</span>}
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
        <p className="py-2 text-sm text-fg-3">No messages yet. A welcome email arrives when your wallet opens.</p>
      )}
      {messages.data && messages.data.length > 0 && (
        <ul aria-label="Messages" className="divide-y divide-rule">
          {messages.data.map((message) => (
            <li key={message.id} className="grid grid-cols-[auto_minmax(0,1fr)] gap-x-4 py-4">
              <MoneyChip tint={subjectTint(message.subject)} icon={InboxIcon} />
              <div className="min-w-0">
                <div className="flex flex-wrap items-baseline justify-between gap-x-4 gap-y-1">
                  <h3 className="font-bold leading-snug">{message.subject}</h3>
                  <time className="text-[0.8125rem] tabular-nums text-fg-3" dateTime={message.sentAt ?? undefined}>
                    {formatTime(message.sentAt)}
                  </time>
                </div>
                {message.body && <p className="mt-1.5 max-w-[72ch] whitespace-pre-line text-[0.9375rem] leading-relaxed text-fg-2">{message.body}</p>}
              </div>
            </li>
          ))}
        </ul>
      )}
    </Card>
  );
}
