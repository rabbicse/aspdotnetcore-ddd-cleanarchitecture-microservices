# Digital Wallet System: Developer and Operator Manual

The end-to-end manual of this repository: what the system is, how it is built, how to run it, operate it and extend
it. It is written for a developer or reviewer new to the code. Each chapter points to the documents that stay
authoritative for their area (Appendix D); where they disagree, the code wins.

A printable copy of the whole manual is [`digital-wallet-manual.pdf`](digital-wallet-manual.pdf) (A4).

## Contents

1. [Overview and the wallet story](01-overview.md)
2. [Architecture](02-architecture.md)
3. [The services one by one](03-services.md)
4. [The event contract](04-event-contract.md)
5. [Getting started](05-getting-started.md)
6. [Clients](06-clients.md)
7. [Security and identity](07-security-identity.md)
8. [Observability](08-observability.md)
9. [Testing](09-testing.md)
10. [CI/CD](10-ci-cd.md)
11. [Operations and troubleshooting](11-operations.md)
12. [Extending the system](12-extending.md)
13. [Appendices: glossary, configuration reference, port map, source documents](13-appendices.md)

## Rebuilding the PDF

The PDF is generated from these Markdown files by `build/build-pdf.mjs` (Markdown to HTML with `marked`, then printed
to PDF by a local Chrome or Edge through `puppeteer-core`; `pdf-lib` sets the metadata). It needs Node.js 20 or
later and an installed Chrome or Edge.

```bash
cd docs/manual/build
npm ci
npm run build                 # writes ../digital-wallet-manual.pdf
# another browser:  CHROME_PATH="/path/to/chrome" npm run build
```

Rebuild it whenever a chapter changes and commit the PDF with the Markdown.
