---
version: 1
slug: "clients-web"
primary_target: "clients/web"
related_targets: ["clients/mobile"]
---

# Surface brief: Digital Wallet clients (web + mobile)

Scope: every screen of clients/web (Next.js) and clients/mobile (Flutter). Visitor mode: Operate (the viewer watches a customer complete the six wallet cases; an engineer opens the developer panel to see the mechanism). Recorded for a walkthrough video at 1440 px desktop and 390 px phone.

Audience/job: hiring managers judge "is this a real fintech product"; engineers judge "is the saga real". Proof: live backend state only. Constraints: keep accessible names used by Playwright and Flutter widget tests (or update the tests deliberately), BDT, no new backend endpoints, WCAG AA, reduced motion.

## Direction contract

THESIS: Money moves like a metro network. Every operation (KYC, top-up, transfer, withdrawal) is a line with stations named after real backend states, and the customer watches the train reach its terminus. Refuses the category default of a balance hero over a feed of rounded cards with a violet accent.

OWN-WORLD: Midnight enamel ground (#070C22 page, #0B1230 panels, #1B2550 hairline rules), porcelain white (#F4F1EA) for text, station ticks and the one action colour (primary buttons are porcelain fills with midnight text). Four line inks, strictly assigned: green #22B14C money in (top-up, transfer received), amber #FFC20E transfer out, cobalt #2F6BFF withdrawal to bank, porcelain line for identity (KYC). Scarlet #E21D2D is reserved for alerts only: rejected, failed, declined, suspended, destructive. Lines bend only at 45 and 90 degrees; stations are porcelain-rimmed circles; interchanges are larger rings. Overpass (Highway Gothic lineage, self-hosted) for display, labels and body, uppercase tracked station labels; Overpass Mono only for ids, keys, amounts in the developer panel. Tabular figures everywhere money appears. Flat enamel, thin porcelain outlines, no gradients, no glass, no glow.

STORY: The viewer sees the network (overview map of the six cases), boards a line (registers, tops up, sends, withdraws), watches the current station ring and the train step forward as Kafka-driven states arrive, and reads the terminus: Arrived (completed) or Suspended (rejected/failed, with the reason code as a service alert, and the hold-release branch drawn). Engineers open the developer panel and see each HTTP call through the gateway (method, path, status, ms, Idempotency-Key, X-Correlation-Id) and each realtime push, colour-tagged by line.

FIRST VIEWPORT: Web wallet at 1440: left station rail (wordmark with interchange mark; Overview, Identity, Wallet, Inbox, Operator, Security; at the bottom "Service status" = realtime Live/Polling and local time). Main column: balance at display scale in tabular Overpass with Available / On hold beneath; to its right the "live line" for the newest in-flight operation (stations, current ring, terminus). Below: Move money as three porcelain-outlined tabs (Top up, Send, Withdraw) with the primary action porcelain-filled; then a departures board of transfers and withdrawals (line chip, from → to, amount, status, time) and the ledger. Developer panel docks on the right (toggle in header, key `), collapsed by default. Mobile: same hierarchy stacked, bottom bar of station-tick tabs, live line under the balance, developer panel as a bottom sheet.

FORM: Midnight transit diagram (challenger wayfinding-cartography-signage-midnight-transit-diagram, chosen by the user from the dealt hand), seed e5010c48. Raises kept: action colour only on pressable things; numerals are the texture; one outcome owns the screen at the terminus (status screen is a full-panel arrival board).

FINISH: unreviewed and undocumented is unfinished; this build ends with the finish review, the verdict, DESIGN.md, and every shipping raster carrying its provenance

Signature interaction: the saga line. On a state change the train dot travels the segment to the next station (220 ms, exponential ease-out) and the station fills; a failure draws the branch to the "Released" station in scarlet-outlined dashes. Reduced motion: no travel, the station fills at once.
