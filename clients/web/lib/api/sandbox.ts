import type { HttpClient } from "./http";

/**
 * The message sandbox: where Notification's emails land in the local stack. The customer's address is derived from
 * their id (Notification never sees personal data), so the inbox is `customer-{customerId}@wallet.example`.
 */

export interface Message {
  id: string;
  subject: string;
  body: string;
  sentAt: string | null;
}

export const customerAddress = (customerId: string) => `customer-${customerId}@wallet.example`;

export function sandboxApi(http: HttpClient) {
  return {
    /** Newest first. */
    async listMessages(to: string): Promise<Message[]> {
      const { data } = await http.request<unknown>("sandbox", `/api/messages?to=${encodeURIComponent(to)}`);
      return normalizeMessages(data);
    },
  };
}

/**
 * Accepts the likely shapes (a plain array, or `{ items }` / `{ messages }`) and field names, so the page keeps
 * working while the sandbox's contract settles.
 */
export function normalizeMessages(data: unknown): Message[] {
  const list = Array.isArray(data)
    ? data
    : isRecord(data) && Array.isArray(data.items)
      ? data.items
      : isRecord(data) && Array.isArray(data.messages)
        ? data.messages
        : [];

  return list
    .filter(isRecord)
    .map((raw, index) => ({
      id: text(raw.id ?? raw.messageId ?? raw.ID) ?? String(index),
      subject: text(raw.subject ?? raw.Subject) ?? "(no subject)",
      body: text(raw.body ?? raw.text ?? raw.Text ?? raw.content ?? raw.snippet ?? raw.Snippet) ?? "",
      sentAt: text(raw.receivedOn ?? raw.sentAt ?? raw.createdOn ?? raw.createdAt ?? raw.receivedAt ?? raw.date ?? raw.Created) ?? null,
    }))
    .sort((a, b) => (b.sentAt ?? "").localeCompare(a.sentAt ?? ""));
}

function isRecord(value: unknown): value is Record<string, unknown> {
  return typeof value === "object" && value !== null && !Array.isArray(value);
}

function text(value: unknown): string | undefined {
  return typeof value === "string" || typeof value === "number" ? String(value) : undefined;
}
