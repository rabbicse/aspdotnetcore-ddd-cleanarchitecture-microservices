"use client";

import { useState, type FormEvent } from "react";
import { api } from "@/lib/api";
import {
  DOCUMENT_CONTENT_TYPES,
  DOCUMENT_KINDS,
  MAX_DOCUMENT_BYTES,
  uploadToPresignedUrl,
  type Customer,
  type DocumentKind,
} from "@/lib/api/kyc";
import { UploadIcon } from "./icons";
import { Button, Card, ErrorNotice, Field, Input, Notice, Select } from "./ui";

type Step = "idle" | "requesting" | "uploading" | "confirming" | "done";

const stepLabels: Record<Step, string> = {
  idle: "Upload",
  requesting: "Preparing…",
  uploading: "Uploading…",
  confirming: "Confirming…",
  done: "Upload",
};

/**
 * The presigned-URL flow (KYC docs/api.md#documents): declare the file to KYC, PUT it straight to object storage
 * with the returned headers, then ask KYC to check what arrived. The file never passes through KYC or this app.
 */
export function DocumentUpload({ customer, onUploaded }: { customer: Customer; onUploaded: () => void }) {
  const [step, setStep] = useState<Step>("idle");
  const [error, setError] = useState<unknown>(null);
  const [fileError, setFileError] = useState<string>();

  async function submit(event: FormEvent<HTMLFormElement>) {
    event.preventDefault();
    const formElement = event.currentTarget;
    const form = new FormData(formElement);
    const file = form.get("file");
    const kind = form.get("kind") as DocumentKind;

    if (!(file instanceof File) || file.size === 0) return setFileError("Choose a file.");
    if (!(DOCUMENT_CONTENT_TYPES as readonly string[]).includes(file.type)) return setFileError("Use a JPEG, PNG or PDF file.");
    if (file.size > MAX_DOCUMENT_BYTES) return setFileError("The file is larger than 10 MB.");
    setFileError(undefined);
    setError(null);

    try {
      setStep("requesting");
      const upload = await api.kyc.requestDocumentUpload(customer.id, { kind, contentType: file.type, size: file.size });
      setStep("uploading");
      await uploadToPresignedUrl(upload, file);
      setStep("confirming");
      await api.kyc.completeDocument(customer.id, upload.documentId);
      setStep("done");
      formElement.reset();
      // The document shows on the customer once the projection has caught up.
      setTimeout(onUploaded, 1500);
    } catch (caught) {
      setError(caught);
      setStep("idle");
    }
  }

  const busy = step !== "idle" && step !== "done";

  return (
    <Card title="Documents (optional)" tint="id" icon={UploadIcon}>
      <p className="mb-4 text-sm text-fg-3">
        Identity document, selfie or proof of address: JPEG, PNG or PDF up to 10 MB. Uploading does not change your status.
      </p>
      <form onSubmit={submit} className="grid gap-4 sm:grid-cols-[minmax(0,14rem)_1fr_auto] sm:items-end">
        <Field label="Kind">
          {(props) => (
            <Select {...props} name="kind" defaultValue="IdentityDocument">
              {DOCUMENT_KINDS.map((kind) => (
                <option key={kind.value} value={kind.value}>
                  {kind.label}
                </option>
              ))}
            </Select>
          )}
        </Field>
        <Field label="File" error={fileError}>
          {(props) => (
            <Input {...props} name="file" type="file" accept={DOCUMENT_CONTENT_TYPES.join(",")} className="py-2 text-sm" />
          )}
        </Field>
        <Button type="submit" variant="secondary" busy={busy}>
          {!busy && <UploadIcon className="size-4" />}
          {stepLabels[step]}
        </Button>
      </form>
      <div className="mt-4 grid gap-3" aria-live="polite">
        {step === "done" && <Notice tone="ok">Uploaded. It appears in your documents in a moment.</Notice>}
        <ErrorNotice error={error} />
      </div>
    </Card>
  );
}
