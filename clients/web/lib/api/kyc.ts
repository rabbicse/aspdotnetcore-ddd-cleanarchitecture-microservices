import { devBus } from "../devbus";
import { ApiError, type HttpClient } from "./http";

/** KYC API (microservices/KYC/docs/api.md). */

export type KycStatus = "Pending" | "Verified" | "Rejected";
export type DocumentKind = "IdentityDocument" | "Selfie" | "ProofOfAddress";

export const DOCUMENT_KINDS: { value: DocumentKind; label: string }[] = [
  { value: "IdentityDocument", label: "Identity document" },
  { value: "Selfie", label: "Selfie" },
  { value: "ProofOfAddress", label: "Proof of address" },
];
export const DOCUMENT_CONTENT_TYPES = ["image/jpeg", "image/png", "application/pdf"] as const;
export const MAX_DOCUMENT_BYTES = 10 * 1024 * 1024;

export interface Address {
  street?: string;
  city?: string;
  state?: string;
  country?: string;
  zipCode?: string;
}

export interface NewCustomer {
  firstName: string;
  lastName: string;
  /** yyyy-MM-dd */
  dob: string;
  customerAddress?: Address;
}

export interface CustomerDocument {
  documentId: string;
  kind: DocumentKind;
  contentType: string;
  size: number;
  uploadedAt: string;
}

export interface Customer {
  id: string;
  firstName: string;
  lastName: string;
  fullName: string;
  dob: string;
  status: KycStatus;
  rejectionReason?: string | null;
  documents?: CustomerDocument[];
}

export interface CustomerPage {
  total: number;
  page: number;
  pageSize: number;
  items: Customer[];
}

export interface DocumentUpload {
  documentId: string;
  uploadUrl: string;
  headers: Record<string, string>;
  expiresAt: string;
}

const customers = "/api/customers";

export function kycApi(http: HttpClient) {
  return {
    async createCustomer(customer: NewCustomer): Promise<string> {
      const { data } = await http.request<{ id: string }>("kyc", customers, { method: "POST", body: customer });
      return data.id;
    },

    /** null while the customer is not (yet) on the read side: reads lag writes by a moment. */
    getCustomer(id: string): Promise<Customer | null> {
      return orNullOn404(http.request<Customer>("kyc", `${customers}/${encodeURIComponent(id)}`));
    },

    /** The signed-in caller's own customer record; null when they have not registered yet. */
    getMyCustomer(): Promise<Customer | null> {
      return orNullOn404(http.request<Customer>("kyc", `${customers}/me`));
    },

    async listCustomers(page: number, pageSize: number): Promise<CustomerPage> {
      const query = new URLSearchParams({ page: String(page), pageSize: String(pageSize) });
      return (await http.request<CustomerPage>("kyc", `${customers}?${query}`)).data;
    },

    async verify(id: string): Promise<void> {
      await http.request("kyc", `${customers}/${encodeURIComponent(id)}/verify`, { method: "POST" });
    },

    async reject(id: string, reason: string): Promise<void> {
      await http.request("kyc", `${customers}/${encodeURIComponent(id)}/reject`, { method: "POST", body: { reason } });
    },

    async requestDocumentUpload(
      customerId: string,
      document: { kind: DocumentKind; contentType: string; size: number },
    ): Promise<DocumentUpload> {
      const path = `${customers}/${encodeURIComponent(customerId)}/documents`;
      return (await http.request<DocumentUpload>("kyc", path, { method: "POST", body: document })).data;
    },

    async completeDocument(customerId: string, documentId: string): Promise<void> {
      const path = `${customers}/${encodeURIComponent(customerId)}/documents/${encodeURIComponent(documentId)}/complete`;
      await http.request("kyc", path, { method: "POST" });
    },
  };
}

export type KycApi = ReturnType<typeof kycApi>;

/**
 * Step 2 of the document flow: PUT the file straight to object storage (MinIO) at the presigned URL, with exactly
 * the headers KYC returned (the content type is part of the signature). This one does not go through our proxy.
 */
export async function uploadToPresignedUrl(upload: DocumentUpload, file: Blob, fetchImpl: typeof fetch = fetch) {
  // Journalled without the query string: it carries the presigned signature.
  const journal = devBus.startHttp({ method: "PUT", url: upload.uploadUrl });
  let response: Response;
  try {
    response = await fetchImpl(upload.uploadUrl, { method: "PUT", headers: upload.headers, body: file });
  } catch {
    journal(null);
    throw new ApiError(0, { title: "Upload failed", detail: "Document storage could not be reached." });
  }
  journal(response);
  if (!response.ok) {
    throw new ApiError(response.status, { title: "Upload failed", detail: `Storage answered ${response.status}.` });
  }
}

export async function orNullOn404<T>(request: Promise<{ data: T }>): Promise<T | null> {
  try {
    return (await request).data;
  } catch (error) {
    if (error instanceof ApiError && error.status === 404) return null;
    throw error;
  }
}
