import { describe, expect, it } from "vitest";
import { ApiError, createHttpClient } from "./http";
import { kycApi, uploadToPresignedUrl } from "./kyc";
import { json, problem, stubFetch } from "./test-fetch";

describe("kycApi", () => {
  it("registers a customer and returns the new id", async () => {
    const stub = stubFetch(json(201, { id: "c1" }));
    const id = await kycApi(createHttpClient(stub.fetch)).createCustomer({ firstName: "Ada", lastName: "Lovelace", dob: "1990-05-17" });
    expect(id).toBe("c1");
    expect(stub.calls[0].url).toBe("/backend/kyc/api/customers");
  });

  it("answers null for a customer the read side does not have yet", async () => {
    const stub = stubFetch(problem(404, { title: "Not Found" }));
    expect(await kycApi(createHttpClient(stub.fetch)).getCustomer("c1")).toBeNull();
  });

  it("pages the customer list", async () => {
    const stub = stubFetch(json(200, { total: 0, page: 2, pageSize: 20, items: [] }));
    await kycApi(createHttpClient(stub.fetch)).listCustomers(2, 20);
    expect(stub.calls[0].url).toBe("/backend/kyc/api/customers?page=2&pageSize=20");
  });

  it("rejects with a reason", async () => {
    const stub = stubFetch(new Response(null, { status: 204 }));
    await kycApi(createHttpClient(stub.fetch)).reject("c1", "Documents do not match");
    expect(stub.calls[0].url).toBe("/backend/kyc/api/customers/c1/reject");
    expect(stub.calls[0].init.body).toBe('{"reason":"Documents do not match"}');
  });
});

describe("uploadToPresignedUrl", () => {
  const upload = {
    documentId: "d1",
    uploadUrl: "http://localhost:19900/kyc-documents/customers/c1/d1?X-Amz-Signature=abc",
    headers: { "Content-Type": "image/png" },
    expiresAt: "2026-12-16T10:15:00Z",
  };

  it("PUTs the file straight to storage with the signed headers", async () => {
    const stub = stubFetch(new Response(null, { status: 200 }));
    const file = new Blob(["png"], { type: "image/png" });
    await uploadToPresignedUrl(upload, file, stub.fetch);
    expect(stub.calls[0].url).toBe(upload.uploadUrl);
    expect(stub.calls[0].init).toMatchObject({ method: "PUT", headers: upload.headers, body: file });
  });

  it("fails when storage refuses the upload", async () => {
    const stub = stubFetch(new Response("SignatureDoesNotMatch", { status: 403 }));
    await expect(uploadToPresignedUrl(upload, new Blob(["x"]), stub.fetch)).rejects.toBeInstanceOf(ApiError);
  });
});
