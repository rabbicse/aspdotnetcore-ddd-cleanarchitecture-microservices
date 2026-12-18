// Writes system-landscape.svg: a one-picture overview of the Digital Wallet System with the tools' logos.
// Regenerate: npm install simple-icons (in this folder or any parent), then
//   node system-landscape.gen.js system-landscape.svg
// Logos: Simple Icons (CC0). Debezium, Loki, PgBouncer, DistCache and the fake partners (in the Partners service) are
// drawn glyphs, and so are the role icons of the components (API, worker, gateway routing, WebSocket hub, identity key).
//
// Services never call each other: each service card is linked only to the Kafka band, with one orange arrow when it
// publishes and one blue arrow when it consumes, and lists the topics on each side (docs/events.md is the contract).
// Services that publish sit above the band, services that only consume sit below it.
const fs = require("fs");
const { C, F, P, GLYPH, add, role, logo, text, line, frame, card, apiPill, storePill, cardTitle, tool } = require("./diagram-kit");
// DistCache (the default cache server; Redis is the opt-in alternative): a drawn lightning-bolt glyph.
GLYPH.cache = `<path d="M13.5 2L5 13.5h6L9.5 22 19 10h-6.2z" fill="#e8a317" stroke="#b7791f" stroke-width="1" stroke-linejoin="round"/>`;
const out = process.argv[2] || "system-landscape.svg";

const OUT = "#f59e0b", OUT_T = "#fcd34d", IN = "#38bdf8", IN_T = "#93d8fb";
const KDASH = "10 7";
// A Kafka arrow in the publish (orange) or consume (blue) colour.
const karrow = (pts, kind) => line(pts, { dash: KDASH, color: kind === "out" ? OUT : IN, w: 3 }).replace("url(#chev)", `url(#chev-${kind})`);

// ---------------------------------------------------------------- layout (2000 wide; text sized for GitHub's column)
const W = 2000, L = 60, R = W - 60, FW = R - L;
// Title, subtitle and, beside them, the legend
add(`<text x="${L}" y="112" ${F} font-size="70" font-weight="700" fill="#ffffff">Digital Wallet <tspan fill="#9fcdf0">reference architecture</tspan></text>`);
add(text(L + 2, 170, "Microservices on .NET 10 and Go · DDD · Clean Architecture · CQRS · event sourcing · sagas · outbox and inbox over Kafka", { size: 24.5, weight: 400, fill: C.muted, anchor: "start" }));
{
  const LX = 1430, LY = 30, LW = R - LX, LH = 214;
  add(`<rect x="${LX}" y="${LY}" width="${LW}" height="${LH}" rx="14" fill="${C.panel}" stroke="${C.cardLine}" stroke-width="1.5"/>`);
  const at = (col, row) => [LX + 26 + col * 230, LY + 38 + row * 44];
  const item = ([x, y], draw, label) => { draw(x, y); add(text(x + 42, y + 8, label, { size: 22, anchor: "start" })); };
  item(at(0, 0), (x, y) => add(role("api", x, y - 14, 28)), "HTTP API");
  item(at(1, 0), (x, y) => add(role("worker", x, y - 14, 28)), "background worker");
  item(at(0, 1), (x, y) => add(logo("pg", x + 14, y, 16)), "data store or fake partner");
  item(at(0, 2), (x, y) => add(line([[x - 4, y], [x + 30, y]])), "HTTP request");
  item(at(1, 2), (x, y) => add(line([[x - 4, y], [x + 30, y]], { dash: "6 5" })), "sign-in keys");
  item(at(0, 3), (x, y) => add(karrow([[x - 4, y], [x + 30, y]], "out")), "publishes");
  item(at(1, 3), (x, y) => add(karrow([[x - 4, y], [x + 30, y]], "in")), "consumes (Kafka)");
}

// Top row: client apps → the edge (gateway, identity)
const TY = 290, TH = 280;
const CAW = 700;
frame(L, TY, CAW, TH, "Client Apps");
const client = (x, w, icon, name, sub) => {
  card(x, TY + 42, w, TH - 72);
  add(logo(icon, x + w / 2, TY + 118, 44));
  add(text(x + w / 2, TY + 204, name, { size: 28, weight: 700 }));
  add(text(x + w / 2, TY + 236, sub, { size: 21, fill: C.muted }));
};
const cw = (CAW - 80) / 2;
client(L + 30, cw, "next", "Web App", "Next.js");
client(L + 50 + cw, cw, "flutter", "Mobile App", "Flutter · Android, iOS");
add(text(L + 4, TY + TH + 42, "Outside the gateway: Chabi sign-in, document upload straight to MinIO", { size: 20, fill: C.muted, anchor: "start" }));
add(text(L + 4, TY + TH + 70, "(presigned URL) and the dev mail sandbox page.", { size: 20, fill: C.muted, anchor: "start" }));

const EX = L + CAW + 120, EW = R - EX;
frame(EX, TY, EW, TH, "Edge");
const CY0 = TY + 42, CHt = TH - 72, GWX = EX + 30, GWW = (EW - 80) / 2, IDX = GWX + GWW + 20, IDW = GWW;
card(GWX, CY0, GWW, CHt);
cardTitle(GWX, CY0, GWW, "dotnet", "API Gateway", 27);
apiPill(GWX + 24, CY0 + 80, GWW - 48, ["route", "YARP"]);
add(text(GWX + GWW / 2, CY0 + 170, "routing · rate limits · CORS", { size: 20.5, fill: C.muted }));
add(text(GWX + GWW / 2, CY0 + 196, "trace and correlation ids", { size: 20.5, fill: C.muted }));
card(IDX, CY0, IDW, CHt);
cardTitle(IDX, CY0, IDW, "go", "Identity", 27);
apiPill(IDX + 24, CY0 + 80, IDW - 48, ["key", "Chabi · RS512 JWTs"]);
storePill(IDX + 24, CY0 + 146, IDW - 48, "pg", "PostgreSQL");

add(line([[L + CAW, TY + TH / 2], [EX - 4, TY + TH / 2]]));
add(text(L + CAW + 60, TY + TH / 2 - 16, "HTTPS", { size: 19, fill: C.muted }));

// ---------------------------------------------------------------- Microservices
// Compact pills for the service cards (a little smaller than the kit's, so five cards fit a row).
const CPH = 50, STEP = 58;
function cpill(x, y, w, spec) {
  const [ic, label] = Array.isArray(spec) ? spec : [/worker|consumer/i.test(spec) ? "worker" : "api", spec];
  add(`<rect x="${x}" y="${y}" width="${w}" height="${CPH}" rx="10" fill="#1d3a5f" stroke="#5b9be0" stroke-width="1.8"/>`);
  add(role(ic, x + 12, y + (CPH - 26) / 2, 26));
  add(text(x + 46, y + CPH / 2 + 7.5, label, { size: 21, weight: 600, fill: "#ffffff", anchor: "start" }));
}
function spill(x, y, w, icon, label) {
  add(`<rect x="${x}" y="${y}" width="${w}" height="${CPH}" rx="10" fill="#0c1624" stroke="${C.cardLine}" stroke-width="1.5"/>`);
  add(logo(icon, x + 25, y + CPH / 2, 17));
  add(text(x + 50, y + CPH / 2 + 7, label, { size: 20, weight: 600, fill: "#ffffff", anchor: "start" }));
}
const PAD = 16, TOPIC = 27;
const bodyH = (s) => Math.max(s.comps.length, s.stores.length) * STEP - (STEP - CPH);
const kafkaH = (s) => (s.out.length ? 34 + s.out.length * TOPIC : 0) + (s.in.length ? 34 + s.in.length * TOPIC : 0) + 8;
// A service card: title; components → data stores; then what it publishes to and consumes from Kafka.
function svc(x, y, w, h, kafkaY, s) {
  card(x, y, w, h);
  cardTitle(x, y, w, s.tech, s.title, 28);
  const by = y + 80, bh = bodyH(s);
  const cw = s.cw || 128, ax = x + PAD, sx = ax + cw + 14, sw = x + w - PAD - sx;
  const ay0 = by + (bh - (s.comps.length * STEP - (STEP - CPH))) / 2;
  const sy0 = by + (bh - (s.stores.length * STEP - (STEP - CPH))) / 2;
  s.comps.forEach((c, i) => cpill(ax, ay0 + i * STEP, s.stores.length ? cw : w - 2 * PAD, c));
  s.stores.forEach(([ic, lb], i) => spill(sx, sy0 + i * STEP, sw, ic, lb));
  if (s.stores.length) {
    const aY = s.comps.map((_, i) => ay0 + i * STEP + CPH / 2), sY = s.stores.map((_, i) => sy0 + i * STEP + CPH / 2);
    const mx = ax + cw + 6;
    if (aY.length === 1 && sY.length === 1 && aY[0] === sY[0]) add(line([[ax + cw, aY[0]], [sx - 2, sY[0]]]));
    else {
      aY.forEach((yy) => add(line([[ax + cw, yy], [mx, yy]], { head: false, w: 2 })));
      const all = [...aY, ...sY];
      add(line([[mx, Math.min(...all)], [mx, Math.max(...all)]], { head: false, w: 2 }));
      sY.forEach((yy) => add(line([[mx, yy], [sx - 2, yy]], { w: 2 })));
    }
  }
  // Kafka section
  add(`<path d="M${x + PAD} ${kafkaY - 14} H${x + w - PAD}" stroke="${C.cardLine}" stroke-width="1.5"/>`);
  let ty = kafkaY + 14;
  const list = (head, color, tcolor, topics) => {
    if (!topics.length) return;
    add(text(x + PAD, ty, head, { size: 17, weight: 700, fill: color, anchor: "start" }));
    ty += 8;
    topics.forEach((t) => { ty += TOPIC; add(text(x + PAD, ty, t, { size: 19, weight: 600, fill: tcolor, anchor: "start" })); });
    ty += 26;
  };
  list("PUBLISHES ▸", OUT, OUT_T, s.out);
  list("CONSUMES ◂", IN, IN_T, s.in);
}

const MY = 680;
const PX = L + 22, PW = FW - 44, CX0 = PX + 18, CWALL = PW - 36, G = 18;
const N = 5, SW = (CWALL - (N - 1) * G) / N;
const colX = (i) => CX0 + i * (SW + G);

const upper = [
  { title: "KYC", tech: "dotnet", comps: ["API", "Worker"],
    stores: [["pg", "PostgreSQL"], ["esdb", "EventStoreDB"], ["mongo", "MongoDB"], ["es", "Elasticsearch"], ["cache", "DistCache"], ["ch", "ClickHouse"], ["minio", "MinIO"]],
    out: ["kyc.customers"], in: ["screening.results", "kyc.customers (projections)"] },
  { title: "Wallet", tech: "dotnet", comps: ["API", "Worker"], stores: [["pg", "PostgreSQL"]],
    out: ["wallet.events", "screening.requests", "payout.requests", "partners.card-charge-requests"],
    in: ["kyc.customers", "screening.results", "payout.results", "partners.card-charge-results"] },
  { title: "Screening", tech: "dotnet", comps: ["API", "Worker"], stores: [["pg", "PostgreSQL"], ["es", "Elasticsearch"], ["cdc", "Debezium"]],
    out: ["screening.results"], in: ["kyc.customers", "screening.requests", "screening.cdc.* (own CDC)"] },
  { title: "Payout", tech: "dotnet", comps: ["API", "Worker"], stores: [["pg", "PostgreSQL"]],
    out: ["payout.results", "partners.bank-payment-requests"], in: ["payout.requests", "partners.bank-payment-results"] },
  { title: "Partners", tech: "dotnet", comps: ["Worker"], stores: [["pg", "PostgreSQL"], ["card", "Card (fake)"], ["bank", "Bank (fake)"]],
    out: ["partners.card-charge-results", "partners.bank-payment-results"], in: ["partners.card-charge-requests", "partners.bank-payment-requests"] },
];
const lower = [
  { title: "Accounting", tech: "dotnet", comps: ["API", "Worker"], stores: [["pg", "PostgreSQL"]],
    out: [], in: ["wallet.events", "screening.requests", "payout.requests", "payout.results"] },
  { title: "Notification", tech: "dotnet", comps: ["Worker"], stores: [["pg", "PostgreSQL"], ["mail", "SMTP (fake)"]],
    out: [], in: ["kyc.customers", "wallet.events"] },
  { title: "Realtime", tech: "go", comps: [["hub", "WebSocket push"]], stores: [],
    out: ["realtime.owners (own index)"], in: ["kyc.customers", "wallet.events", "realtime.owners"] },
  { title: "Audit", tech: "go", comps: ["Worker", "API"], stores: [["ch", "ClickHouse"]],
    out: [], in: ["all 10 domain topics", "(the envelope only)"] },
  { title: "Analytics", tech: "go", comps: ["Worker", "API"], stores: [["ch", "ClickHouse"]],
    out: [], in: ["all 10 domain topics", "(payloads, no names)"] },
];
const rowDims = (row) => {
  const body = Math.max(...row.map(bodyH));
  const kafka = Math.max(...row.map(kafkaH));
  return { body, kafka, h: 80 + body + 34 + kafka + 10 };
};
const U = rowDims(upper), Lw = rowDims(lower);

const UY = MY + 70;                 // upper row top
const KY = UY + U.h + 120, KH = 300; // Kafka band
const LY2 = KY + KH + 120;          // lower row top
const MH = LY2 + Lw.h + 40 - MY;
frame(L, MY, FW, MH, "Microservices");

upper.forEach((s, i) => svc(colX(i), UY, SW, U.h, UY + 80 + U.body + 34, s));
lower.forEach((s, i) => svc(colX(i), LY2, SW, Lw.h, LY2 + 80 + Lw.body + 34, s));

// Kafka band
card(PX, KY, PW, KH, "#14263d");
add(`<rect x="${PX}" y="${KY}" width="${PW}" height="${KH}" rx="14" fill="none" stroke="#e0e0e0" stroke-opacity="0.35" stroke-width="2"/>`);
add(logo("kafka", PX + 64, KY + 62, 40));
add(text(PX + 124, KY + 56, "Event Bus · Apache Kafka", { size: 30, weight: 700, anchor: "start" }));
add(text(PX + 124, KY + 90, "The only link between services: each publishes through an outbox in its own database (relay) and consumes behind an inbox.", { size: 21, fill: C.muted, anchor: "start" }));
{
  const chip = (x, y, t, dim) => {
    const w = t.length * 10.6 + 34;
    add(`<rect x="${x}" y="${y}" width="${w}" height="42" rx="21" fill="${dim ? "none" : "#0c1624"}" stroke="${dim ? C.dim : C.cardLine}" stroke-width="1.5"${dim ? ' stroke-dasharray="5 4"' : ""}/>`);
    add(text(x + w / 2, y + 28, t, { size: 19, weight: 600, fill: dim ? C.muted : C.text }));
    return w;
  };
  const rows = [
    ["kyc.customers", "screening.requests", "screening.results", "wallet.events", "payout.requests", "payout.results"],
    ["partners.card-charge-requests", "partners.card-charge-results", "partners.bank-payment-requests", "partners.bank-payment-results"],
  ];
  rows.forEach((r, ri) => {
    let x = PX + 28;
    r.forEach((t) => { x += chip(x, KY + 112 + ri * 52, t, false) + 12; });
  });
  // internal topics and dead letters, dimmed
  let x = PX + 28;
  [ "internal: realtime.owners", "screening.cdc.* (Debezium)", "Kafka Connect offsets", "dead letters: <service>.dlq, one per consumer group" ]
    .forEach((t) => { x += chip(x, KY + 112 + 2 * 52 + 6, t, true) + 12; });
}

// One arrow per direction per service, straight between the card and the band.
const OFF = 26;
upper.forEach((s, i) => {
  const cx = colX(i) + SW / 2, y0 = UY + U.h + 4, y1 = KY - 4;
  if (s.out.length) add(karrow([[cx - OFF, y0], [cx - OFF, y1]], "out"));
  if (s.in.length) add(karrow([[cx + OFF, y1], [cx + OFF, y0]], "in"));
});
lower.forEach((s, i) => {
  const cx = colX(i) + SW / 2, y0 = KY + KH + 4, y1 = LY2 - 4;
  if (s.in.length) add(karrow([[cx + OFF, y0], [cx + OFF, y1]], "in"));
  if (s.out.length) add(karrow([[cx - OFF, y1], [cx - OFF, y0]], "out"));
});
const LBX = colX(0) + SW / 2 + OFF + 18;
add(text(LBX, UY + U.h + 66, "publish and consume", { size: 19, fill: C.muted, anchor: "start" }));
add(text(LBX, LY2 - 54, "consume only", { size: 19, fill: C.muted, anchor: "start" }));

// The gateway routes to the APIs (Partners, Notification and Audit have no route); identity's keys go to every API.
const GXc = GWX + GWW / 2, IXc = IDX + IDW / 2;
add(line([[GXc, CY0 + CHt], [GXc, MY - 6]]));
add(text(GXc + 14, MY - 66, "HTTP: /kyc /wallet /screening /payout", { size: 19, fill: C.muted, anchor: "start" }));
add(text(GXc + 14, MY - 40, "/accounting /analytics · WebSocket /realtime", { size: 19, fill: C.muted, anchor: "start" }));
add(line([[IXc + 120, CY0 + CHt], [IXc + 120, MY - 6]], { dash: "7 6" }));
add(text(IXc + 134, MY - 40, "JWKS", { size: 19, fill: C.muted, anchor: "start" }));

// Observability and platform & delivery, side by side
const BH = 260, BW = (FW - 24) / 2, BY = MY + MH + 90, OY = BY + 92;
const spread = (x0, i) => x0 + 100 + i * (BW - 200) / 4;
add(line([[spread(L, 0), MY + MH], [spread(L, 0), BY - 6]], { dash: "6 5" }));
add(text(spread(L, 0) + 14, MY + MH + 54, "OTLP from every service: traces, metrics, logs", { size: 19, fill: C.muted, anchor: "start" }));
frame(L, BY, BW, BH, "Observability");
add(`<rect x="${spread(L, 1) - 88}" y="${BY + 36}" width="${spread(L, 3) - spread(L, 1) + 176}" height="${BH - 60}" rx="14" fill="none" stroke="${C.dim}" stroke-width="1.5" stroke-dasharray="6 5"/>`);
tool(spread(L, 0), OY, "otel", "OpenTelemetry", "collector");
tool(spread(L, 1), OY, "jaeger", "Jaeger", "traces");
tool(spread(L, 2), OY, "prom", "Prometheus", "metrics, alerts");
tool(spread(L, 3), OY, "loki", "Loki", "logs");
tool(spread(L, 4), OY, "grafana", "Grafana", "dashboards");
add(line([[spread(L, 0) + 46, OY], [spread(L, 1) - 92, OY]]));
add(line([[spread(L, 3) + 92, OY], [spread(L, 4) - 46, OY]]));

const PBX = L + BW + 24;
frame(PBX, BY, BW, BH, "Platform & Delivery");
tool(spread(PBX, 0), OY, "docker", "Docker Compose", "overlays");
tool(spread(PBX, 1), OY, "gha", "GitHub Actions", "CI, E2E");
tool(spread(PBX, 2), OY, "pool", "PgBouncer", "pooling");
tool(spread(PBX, 3), OY, "cdc", "Kafka Connect", "Debezium CDC");
tool(spread(PBX, 4), OY, "k6", "k6", "load tests");

const H = BY + BH + 50;
const marker = (id, color) => `<marker id="${id}" viewBox="0 0 14 14" refX="12" refY="7" markerWidth="16" markerHeight="16" orient="auto-start-reverse" markerUnits="userSpaceOnUse"><path d="M2 1.5 L12 7 L2 12.5" fill="none" stroke="${color}" stroke-width="2.4"/></marker>`;
const svg = `<svg xmlns="http://www.w3.org/2000/svg" viewBox="0 0 ${W} ${H}" width="${W}" height="${H}" role="img" aria-label="Digital Wallet reference architecture">
<title>Digital Wallet reference architecture</title>
<defs>
${marker("chev", C.line)}
${marker("chev-out", OUT)}
${marker("chev-in", IN)}
</defs>
<rect width="${W}" height="${H}" fill="${C.bg}"/>
${P.join("\n")}
</svg>
`;
fs.writeFileSync(out, svg);
console.log("wrote", out, W + "x" + H);
