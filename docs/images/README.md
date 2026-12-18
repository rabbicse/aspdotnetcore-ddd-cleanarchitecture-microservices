# Images

`architecture-overview.svg` is the one-picture overview the repository README shows. It covers the whole Digital
Wallet System:

- **Client apps**: the Next.js web app and the Flutter mobile app.
- **Edge**: Chabi (Go, issues RS512 JWTs that the APIs verify locally), the YARP API gateway (:18090) and the Realtime
  WebSocket push service (Go, :18086, fed from `kyc.customers` and `wallet.events`). The gateway is the stack's single
  public entry point: the clients reach KYC, Wallet and Realtime only through it.
- **Microservices**, each with its own stores: KYC, Screening, Wallet, Payout, Accounting and Notification on .NET 10;
  Audit and Analytics in Go on ClickHouse. The fake card gateway, fake bank, SMTP sandbox and Debezium CDC are drawn
  as dashed partner/tool chips.
- **Apache Kafka**, the only link between the services (transactional outbox and inbox, a dead-letter topic per
  service), with the topics of the [event contract](../events.md).
- **Observability**: OpenTelemetry Collector to Jaeger, Prometheus (with the stuck-payout alert) and Loki, shown in
  Grafana.

The SVGs are the source; they are hand-written, self-contained (no external fonts or scripts, system font stack) and
scale with their `viewBox`. There are two variants with the same layout: `architecture-overview.svg` (light) and
`architecture-overview-dark.svg` (dark), for a `<picture>` that follows GitHub's theme. Change both when the
architecture changes. The PNGs (`architecture-overview.png`, `architecture-overview-dark.png`, 1760 px wide) are
exports for places that cannot show SVG; render them with headless Chrome at device scale factor 2 and an 880 px wide
page.

The detailed, code-traced diagrams are in [docs/system-design](../system-design/README.md).
