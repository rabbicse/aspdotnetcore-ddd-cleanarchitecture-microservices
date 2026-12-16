import { describe, expect, it } from "vitest";
import { ApiError, createHttpClient, describeProblem } from "./http";
import { json, problem, stubFetch } from "./test-fetch";

describe("createHttpClient", () => {
  it("calls the service through the /backend proxy and returns the JSON body", async () => {
    const stub = stubFetch(json(200, { id: "c1" }));
    const response = await createHttpClient(stub.fetch).request<{ id: string }>("kyc", "/api/customers/c1");
    expect(stub.calls[0].url).toBe("/backend/kyc/api/customers/c1");
    expect(stub.calls[0].init.method).toBe("GET");
    expect(response.data).toEqual({ id: "c1" });
  });

  it("sends a JSON body and the extra headers", async () => {
    const stub = stubFetch(json(201, { id: "c1" }));
    await createHttpClient(stub.fetch).request("wallet", "/api/x", {
      method: "POST",
      body: { amount: 100 },
      headers: { "Idempotency-Key": "k1" },
    });
    const headers = stub.calls[0].init.headers as Record<string, string>;
    expect(headers["Content-Type"]).toBe("application/json");
    expect(headers["Idempotency-Key"]).toBe("k1");
    expect(stub.calls[0].init.body).toBe('{"amount":100}');
  });

  it("returns null for 204 No Content", async () => {
    const stub = stubFetch(new Response(null, { status: 204 }));
    const response = await createHttpClient(stub.fetch).request("kyc", "/api/customers/c1/verify", { method: "POST" });
    expect(response.status).toBe(204);
    expect(response.data).toBeNull();
  });

  it("turns problem details into an ApiError", async () => {
    const stub = stubFetch(
      problem(400, {
        title: "One or more validation errors occurred.",
        status: 400,
        errors: { FirstName: ["'First Name' must not be empty."] },
      }),
    );
    const error = await createHttpClient(stub.fetch).request("kyc", "/api/customers").catch((e: unknown) => e);
    expect(error).toBeInstanceOf(ApiError);
    const apiError = error as ApiError;
    expect(apiError.status).toBe(400);
    expect(apiError.retryable).toBe(false);
    expect(apiError.problem.errors?.FirstName).toEqual(["'First Name' must not be empty."]);
    expect(apiError.message).toBe("One or more validation errors occurred. 'First Name' must not be empty.");
  });

  it("reports a failure without a body by its status", async () => {
    const stub = stubFetch(new Response(null, { status: 503 }));
    const error = (await createHttpClient(stub.fetch).request("wallet", "/x").catch((e: unknown) => e)) as ApiError;
    expect(error.status).toBe(503);
    expect(error.retryable).toBe(true);
    expect(error.message).toBe("Request failed (503).");
  });

  it("reports a network failure as status 0, retryable", async () => {
    const stub = stubFetch(new TypeError("fetch failed"));
    const error = (await createHttpClient(stub.fetch).request("wallet", "/x").catch((e: unknown) => e)) as ApiError;
    expect(error).toBeInstanceOf(ApiError);
    expect(error.status).toBe(0);
    expect(error.retryable).toBe(true);
  });

  it("lets an abort through untouched", async () => {
    const stub = stubFetch(new DOMException("aborted", "AbortError"));
    await expect(createHttpClient(stub.fetch).request("kyc", "/x")).rejects.toMatchObject({ name: "AbortError" });
  });
});

describe("describeProblem", () => {
  it("does not repeat a detail equal to the title", () => {
    expect(describeProblem(409, { title: "Conflict", detail: "Conflict" })).toBe("Conflict");
  });
});
