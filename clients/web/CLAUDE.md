# CLAUDE.md: web client

Loaded when working in this folder; the root `CLAUDE.md` has the shared commands and cross-service rules.
Paths under `docs/`, `devops/` and `microservices/` are from the repository root.

@AGENTS.md

Before changing the UI, read the root `DESIGN.md` (B3 "Pine and mint" design system) and `PRODUCT.md` and
`.impeccable/surfaces/clients-web.md`.
Playwright specs locate elements by accessible name (roles, labels, button text): keep those names or update the tests.

`clients/web` is a Next.js app (server-side proxy `/backend/{kyc,wallet,sandbox}`: kyc and wallet to
the gateway (`GATEWAY_URL`), sandbox direct; overlay `web` depends on `gateway` and the scripts add it; `AUTH_MODE` `none|chabi`
(chabi: MFA step, passkeys, `/security`, reset/verify pages, `proxy.ts` guards pages; `e2e/auth.spec.ts` with `E2E_AUTH_MODE=chabi`);
`npm run lint` / `typecheck` / `test` / `build`; `web-ci.yml`; Playwright browser E2E of the six cases in `e2e/`,
`E2E_WEB_URL=http://localhost:13080 npm run test:e2e`, skips if unset, accessible locators only; `web-e2e.yml`).

`npm run dev` serves on :3000 (copy `.env.example` to `.env.local`).
