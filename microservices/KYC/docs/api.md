# API reference

Base URL when running with Docker: `http://localhost:8080`. The machine-readable contract is served at
`/openapi/v1.json` (built-in .NET OpenAPI; paste it into any OpenAPI viewer).

## Authentication

With `Auth:Enabled=true` the API requires a [Chabi](../../../docs/identity.md) access token
(`Authorization: Bearer <token>`, RS512, verified locally against Chabi's JWKS) on every endpoint except `/health/*`
and `/openapi/v1.json`. Some endpoints also need an operator permission from the token's `permissions` claim:

| Access | Endpoints |
|---|---|
| Anonymous | `GET /health/live`, `GET /health/ready`, `GET /openapi/v1.json` (outside Production) |
| Any authenticated caller | `POST /api/customers`, `POST /api/customers/async`, `GET /api/customers/me` |
| The owner, or an operator | `GET /api/customers/{id}`, `PUT /api/customers/{id}`, `POST .../documents`, `POST .../documents/{documentId}/complete`, `GET .../documents/{documentId}/download-url`, `GET /api/jobs/{id}` (and its old address) |
| `kyc:read` | `GET /api/customers` (list), `GET /api/customers/search`, `GET /api/analytics/*` |
| `kyc:review` | `POST /api/customers/{id}/verify`, `POST /api/customers/{id}/reject`, `DELETE /api/customers/{id}` |

No token, or an invalid one: `401` with `WWW-Authenticate: Bearer`. A valid token without the permission: `403`.
Chabi's `operator` role carries both permissions.

### Ownership

A **customer** is a caller whose token has neither `kyc:read` nor `kyc:review`; an **operator** has at least one of
them and may act on every customer.

- `POST /api/customers` (and `/async`) records the token's `sub` as the customer's owner (`ownerId` in responses). A
  user owns at most one customer: registering again while that one is not deleted is a `409`.
- A customer may read and update only the customer they own, and start, complete and download only its documents.
  Someone else's customer is a `403` (also for a document id that does not exist on it); an unknown customer id a `404`.
  A customer registered while auth was off has no owner and is for operators only.
- `GET /api/customers/me` returns the caller's own customer, `404` while they have none (or before the registration has
  reached the read model, a moment after `201`).
- `GET /api/jobs/{id}`: the user who queued the job, or an operator; anyone else `403`. `Idempotency-Key`s are per user.
- The owner id leaves KYC in one event only, `kyc.customer-verified.v1` (`ownerId`), so Wallet can give the wallet the
  same owner.

Auth is **off** in `Development`, `Docker` and `Testing` (`appsettings.*.json`): the compose stack turns it on only with
the `identity` overlay, which sets `Auth__*` on the `api` service. The examples below omit the header.

## Endpoints

| Method | Path | Success | Errors |
|---|---|---|---|
| `POST` | `/api/customers` | `201` + `Location`, body `{ "id": "<guid>" }` | `400`, `409` (auth on: the caller already has one), `415`, `500` |
| `POST` | `/api/customers/async` | `202` + `Location: /api/jobs/{id}`, body `{ "jobId": "<guid>" }`; optional `Idempotency-Key` header | `400` |
| `GET` | `/api/jobs/{id}` | `200` job state (status, attempts, timestamps, result, error) | `403`, `404` |
| `GET` | `/api/customers/jobs/{id}` | `308` redirect to `/api/jobs/{id}` (old address, kept for existing clients) | — |
| `GET` | `/api/customers/me` | `200` the caller's own customer (see [ownership](#ownership)) | `404` |
| `GET` | `/api/customers/{id}` | `200` customer (with `status`, `ownerId`) | `403`, `404` |
| `PUT` | `/api/customers/{id}` | `204`; a verified or rejected customer goes back to `Pending` | `400`, `403`, `404`, `409` |
| `POST` | `/api/customers/{id}/verify` | `204` | `404`, `409` |
| `POST` | `/api/customers/{id}/reject` | `204`; body `{ "reason": "..." }` | `400`, `404`, `409` |
| `DELETE` | `/api/customers/{id}` | `204` (soft delete) | `404` |
| `POST` | `/api/customers/{id}/documents` | `201` presigned upload: `documentId`, `uploadUrl`, `headers`, `expiresAt` (see [documents](#documents)) | `400`, `403`, `404`, `409`, `503` |
| `POST` | `/api/customers/{id}/documents/{documentId}/complete` | `204` | `403`, `404`, `409`, `503` |
| `GET` | `/api/customers/{id}/documents/{documentId}/download-url` | `200` presigned download: `url`, `expiresAt` | `403`, `404`, `503` |
| `GET` | `/api/customers?page=&pageSize=` | `200` one page of customers (see [list](#list)) | `400` |
| `GET` | `/api/customers/search?q=&status=&page=&pageSize=` | `200` one page of search hits | `400`, `503` |
| `GET` | `/api/analytics/funnel` | `200` registrations, verified, rejected, pending, rate | `400`, `503` |
| `GET` | `/api/analytics/verification-time` | `200` avg / median / p95 seconds to the first decision | `400`, `503` |
| `GET` | `/api/analytics/daily` | `200` event counts per day and event type | `400`, `503` |
| `GET` | `/api/analytics/by-country` | `200` funnel per country | `400`, `503` |
| `GET` | `/api/analytics/by-age-band` | `200` funnel per age band | `400`, `503` |
| `GET` | `/health/live` | `200` | — |
| `GET` | `/health/ready` | `200` | `503` |

## Create a customer

Fields: `firstName` and `lastName` (required, max 100 chars), `dob` (required, between 1900-01-01 and today),
`customerAddress` (optional; `street`, `city`, `state`, `country`, `zipCode`, each max 200 chars).

```bash
curl -i -X POST http://localhost:8080/api/customers \
  -H 'Content-Type: application/json' \
  -d '{
        "firstName": "Ada",
        "lastName": "Lovelace",
        "dob": "1990-05-17",
        "customerAddress": { "street": "12 St James Square", "city": "London", "country": "United Kingdom", "zipCode": "SW1Y 4JH" }
      }'
```

```http
HTTP/1.1 201 Created
Location: http://localhost:8080/api/Customers/3f2c9d0e-6c8a-4a0b-9b1e-2f6f1d7a5c11
Content-Type: application/json

{ "id": "3f2c9d0e-6c8a-4a0b-9b1e-2f6f1d7a5c11" }
```

## Create in the background

Validates immediately, then queues the registration as a background job (see
[background jobs](architecture.md#background-jobs)). Use it when the caller doesn't need the id right away.

```bash
curl -i -X POST http://localhost:8080/api/customers/async \
  -H 'Content-Type: application/json' \
  -H 'Idempotency-Key: signup-7f3a' \
  -d '{"firstName":"Grace","lastName":"Hopper","dob":"1985-12-09"}'
```

```http
HTTP/1.1 202 Accepted
Location: http://localhost:8080/api/Jobs/019b2a4e-8c1d-7c3e-9a51-6d0f2b7e4c90
Content-Type: application/json

{ "jobId": "019b2a4e-8c1d-7c3e-9a51-6d0f2b7e4c90" }
```

- **`Idempotency-Key`** (optional, 1 to 200 characters): sending the same request again with the same key returns the
  job queued the first time (same `jobId`) and registers nobody twice. Use it when a client may retry after a timeout.
  Keys are unique per job kind and user (with auth on, two users' keys never collide) and are forgotten when the job is
  purged (7 days after it finished, by default).
- With auth on, the job belongs to the caller: only they (and operators) may read it, and the customer it registers is
  theirs.
- A `400` means nothing was queued: the body is validated before the job is stored.

Follow the job at the `Location`:

```bash
curl http://localhost:8080/api/jobs/019b2a4e-8c1d-7c3e-9a51-6d0f2b7e4c90
```

```json
{
  "id": "019b2a4e-8c1d-7c3e-9a51-6d0f2b7e4c90",
  "kind": "customers.create.v1",
  "status": "Succeeded",
  "attempts": 1,
  "maxAttempts": 5,
  "createdAt": "2026-12-15T09:40:01.120+00:00",
  "startedAt": "2026-12-15T09:40:01.131+00:00",
  "finishedAt": "2026-12-15T09:40:01.214+00:00",
  "nextAttemptAt": null,
  "result": { "customerId": "3f2c9d0e-6c8a-4a0b-9b1e-2f6f1d7a5c11" },
  "error": null
}
```

| `status` | Meaning |
|---|---|
| `Queued` | Waiting for a worker. After a failed attempt, `error` says why and `nextAttemptAt` says when it is retried. |
| `Running` | A worker is running it. |
| `Succeeded` | Done; `result.customerId` is the new customer. |
| `Failed` | Gave up: the input can never succeed (validation, business rule; no retry), or all `maxAttempts` failed. `error` says why. |

Unknown ids (and jobs purged after their retention period) return `404` problem details.

## Verification lifecycle

A customer is registered as `Pending` and is then either verified or rejected. Only a pending customer can be
verified or rejected; asking for any other transition is a `409` whose `detail` is the domain's explanation.

Normally **Screening decides**: it screens the name of every new or updated customer against the sanctions list, and
KYC.Worker applies its answer (`screening.customer-cleared.v1` verifies, `screening.customer-flagged.v1` rejects with
the reason "Failed sanctions screening"); see [screening results](architecture.md#screening-results). The status
changes a moment after registration, asynchronously. An operator can still decide by hand with the endpoints below;
a screening result for a customer that is already decided, or about details that have changed since, is ignored.

```bash
curl -X POST http://localhost:8080/api/customers/$ID/verify                     # 204, status Verified
curl -X POST http://localhost:8080/api/customers/$ID/reject \
  -H 'Content-Type: application/json' -d '{"reason":"Documents do not match"}'   # 204, status Rejected
curl -X PUT http://localhost:8080/api/customers/$ID \
  -H 'Content-Type: application/json' \
  -d '{"firstName":"Ada","lastName":"Byron","dob":"1990-05-17"}'                # 204, status back to Pending
curl -X DELETE http://localhost:8080/api/customers/$ID                          # 204, customer disappears
```

`PUT` replaces all details (omitting `customerAddress` clears it). Sending the current details changes nothing.
Changing the details of a verified or rejected customer resets it to `Pending`, because what was checked is no longer what
is on file. A deleted customer is kept in the database but is invisible to every query and accepts no changes (`404`).

## Documents

Identity documents, selfies and proofs of address go straight between the client and object storage (MinIO, S3 API);
the API only hands out short-lived presigned URLs and checks what arrived. Allowed: `image/jpeg`, `image/png`,
`application/pdf`, 1 byte to 10 MiB, at most 20 documents per customer. Kinds: `IdentityDocument`, `Selfie`,
`ProofOfAddress`. Uploading does not change the customer's verification status.

```bash
# 1. declare the file: kind, content type and exact size
curl -s -X POST http://localhost:8080/api/customers/$ID/documents \
  -H 'Content-Type: application/json' -d '{"kind":"Selfie","contentType":"image/jpeg","size":48213}'
# 201 {"documentId":"…","uploadUrl":"http://localhost:19900/kyc-documents/customers/…?X-Amz-…","headers":{"Content-Type":"image/jpeg"},"expiresAt":"…"}

# 2. upload it to the URL with the returned headers (the content type is part of the signature) before expiresAt (15 min)
curl -s -X PUT "$UPLOAD_URL" -H 'Content-Type: image/jpeg' --data-binary @selfie.jpg

# 3. confirm: KYC checks the stored size and type, then publishes kyc.customer-document-uploaded.v1
curl -s -X POST http://localhost:8080/api/customers/$ID/documents/$DOC/complete   # 204

# 4. a moment later (eventual consistency) it is listed on the customer and downloadable for 5 minutes
curl -s http://localhost:8080/api/customers/$ID                                    # "documents":[{"documentId":…,"kind":"Selfie",…}]
curl -s http://localhost:8080/api/customers/$ID/documents/$DOC/download-url        # {"url":"…","expiresAt":"…"}
```

- `409` on complete: nothing was uploaded yet, or the file differs from what was declared. A mismatched file is
  deleted and the document stays pending; declare a new upload.
- Completing twice is harmless (`204`, announced once). A pending document has no download URL (`404`).
- `503`: document storage is not configured (`Documents:S3:ServiceUrl` unset, i.e. no `minio` overlay); nothing changes.

## Read

```bash
curl http://localhost:8080/api/customers/3f2c9d0e-6c8a-4a0b-9b1e-2f6f1d7a5c11
curl "http://localhost:8080/api/customers?page=1&pageSize=20"   # paged: pageSize 1..100, default 20
```

Reads come from MongoDB through the DistCache cache, so a customer may take a moment to appear after creation
(see [consistency](architecture.md#consistency)).

### List

`GET /api/customers` returns one page at a time (skip/take paging over the read model):

| Parameter | Rules |
|---|---|
| `page` | Optional, 1..100,000 (default 1) |
| `pageSize` | Optional, 1..100 (default 20); larger values are rejected, not clamped |

```json
{
  "total": 42,
  "page": 1,
  "pageSize": 20,
  "items": [
    {
      "id": "3f2c9d0e-6c8a-4a0b-9b1e-2f6f1d7a5c11",
      "firstName": "Ada",
      "lastName": "Lovelace",
      "dob": "1990-05-17T00:00:00Z",
      "status": "Pending",
      "fullName": "Ada Lovelace"
    }
  ]
}
```

`total` counts every customer, across all pages. Customers come in a stable order (by id, not by registration time),
so walking `page = 1, 2, ...` while nothing changes visits each customer once; a page past the end is `200` with an
empty `items` array. Invalid parameters (out of range or not a number) are a `400` problem document naming the field
(`Page`, `PageSize`, or the raw query parameter name when it is not a number). Pages are cached like single
customers; any change to a customer makes every cached page stale at once
(see [read flow](architecture.md#read-flow)).

## Search

```bash
curl "http://localhost:8080/api/customers/search?q=lovelase"                    # typo tolerant
curl "http://localhost:8080/api/customers/search?q=lov&status=Verified&page=1&pageSize=20"   # prefix + filter
```

| Parameter | Rules |
|---|---|
| `q` | Required, 1..100 characters. Matched against first, last and full name: fuzzy (`AUTO`) and by prefix |
| `status` | Optional: `Pending`, `Verified` or `Rejected` (any casing) |
| `page` | Optional, >= 1 (default 1) |
| `pageSize` | Optional, 1..100 (default 20). `page * pageSize` may not exceed 10,000 |

```json
{
  "total": 1,
  "page": 1,
  "pageSize": 20,
  "hits": [
    {
      "id": "3f2c9d0e-6c8a-4a0b-9b1e-2f6f1d7a5c11",
      "fullName": "Ada Lovelace",
      "status": "Pending",
      "score": 2.87,
      "highlights": ["Ada <em>Lovelace</em>"]
    }
  ]
}
```

No match is `200` with an empty `hits` array. Invalid parameters are a `400` naming the field (`Query`, `Status`, `Page`,
`PageSize`); an unreachable search engine is a `503`. Hits are best match first; `score` is only comparable within one
response. Search is served by Elasticsearch and is eventually consistent with writes (see
[search](architecture.md#search-elasticsearch)). Date of birth and street address are not searchable by design.

## Analytics

Aggregates from the ClickHouse fact table (see [analytics](architecture.md#analytics)). They answer `503` unless
`Analytics:Enabled` is true, and they are eventually consistent with the customer endpoints (a second or two behind).

Every endpoint takes an optional UTC window `?from=&to=` (ISO 8601; a value without an offset is UTC), half-open
`[from, to)`. `to` defaults to now and `from` to 30 days before `to`. `from` must be before `to` and the window can
span at most 366 days, otherwise `400` with the problem under `errors.From`.

Funnel, verification time and the two breakdowns describe the **customers registered in the window** (a cohort), each
counted once by its *first* decision, whenever that happened. `daily` instead counts every event that happened in the window.

```bash
curl 'http://localhost:8080/api/analytics/funnel?from=2026-01-01&to=2026-02-01'
# {"from":"2026-01-01T00:00:00Z","to":"2026-02-01T00:00:00Z","registrations":4,"verified":2,"rejected":1,"pending":1,"verificationRate":0.5}

curl 'http://localhost:8080/api/analytics/verification-time?from=2026-01-01&to=2026-02-01'
# {"from":"...","to":"...","decided":3,"averageSeconds":8400,"medianSeconds":7200,"p95Seconds":14400}
#   durations are null while no customer of the window has been decided

curl 'http://localhost:8080/api/analytics/daily?from=2026-01-05&to=2026-01-07'
# [{"day":"2026-01-05","eventType":"Created","count":1},{"day":"2026-01-05","eventType":"Verified","count":1}, ...]

curl 'http://localhost:8080/api/analytics/by-country'
# [{"key":"United Kingdom","registrations":2,"verified":1,"rejected":1,"verificationRate":0.5},
#  {"key":"","registrations":1,...}]          "" = no country given at registration

curl 'http://localhost:8080/api/analytics/by-age-band'
# [{"key":"25-34","registrations":2,"verified":1,"rejected":0,"verificationRate":0.5}, ...]
```

- `verificationRate` = verified / registrations, rounded to 4 decimals (0 when there are no registrations).
- Event types: `Created`, `Updated`, `Verified`, `Rejected`, `Deleted`. Age bands: `0-17`, `18-24`, `25-34`, `35-44`,
  `45-54`, `55-64`, `65+`, at the time of registration.
- Country and age band come from the registration; a later address change does not move a customer to another group.

## Errors

All errors are `application/problem+json` ([RFC 9457](https://www.rfc-editor.org/rfc/rfc9457)).

Validation failure (`400`):

```json
{
  "type": "https://tools.ietf.org/html/rfc9110#section-15.5.1",
  "title": "One or more validation errors occurred.",
  "status": 400,
  "errors": {
    "FirstName": ["'First Name' must not be empty."],
    "Dob": ["Date of birth cannot be in the future."]
  }
}
```

Not found (`404`): `{ "title": "Not Found", "status": 404, ... }`.
Unauthenticated (`401`, empty body, `WWW-Authenticate: Bearer`) and forbidden (`403`): see [authentication](#authentication).
Unexpected failure (`500`): a generic problem document with a `traceId`; details are only in the server log, never in the response.

## Breaking changes versus the .NET 8 version

- `GET /api/customers` is paged and returns `{ total, page, pageSize, items }` (20 per page by default, at most 100).
  The .NET 8 version returned a `Result` wrapper object around every customer, and an intermediate version a plain array.
- Error bodies are problem-details documents, not ad-hoc objects.
- Swagger UI (Swashbuckle) is gone; use `/openapi/v1.json`. Point Scalar, Swagger UI or Postman at it if you want a UI.

Runnable versions of these calls live in [`KYC.API.http`](../src/Presentation/KYC.API/KYC.API.http) (VS Code REST Client / Rider / Visual Studio).
