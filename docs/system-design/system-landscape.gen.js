// Writes system-landscape.svg: a one-picture overview of the Digital Wallet System with the tools' logos.
// Regenerate: npm install simple-icons (in this folder or any parent), then
//   node system-landscape.gen.js system-landscape.svg
// Logos: Simple Icons (CC0). Debezium, Loki, PgBouncer and the fake partners (in the Partners service) are drawn glyphs, and so are the role
// icons of the components (API, worker, gateway routing, WebSocket hub, identity key).
const fs = require("fs");
const { C, F, P, add, role, logo, text, line, both, frame, card, apiPill, storePill, cardTitle, service, tool } = require("./diagram-kit");
const out = process.argv[2] || "system-landscape.svg";

// ---------------------------------------------------------------- layout (2000 wide; text sized for GitHub's column)
const W = 2000, L = 60, R = W - 60, FW = R - L;
// Title, subtitle and, beside them, the legend
add(`<text x="${L}" y="112" ${F} font-size="70" font-weight="700" fill="#ffffff">Digital Wallet <tspan fill="#9fcdf0">reference architecture</tspan></text>`);
add(text(L + 2, 170, "Microservices on .NET 10 and Go · DDD · Clean Architecture · CQRS · event sourcing · sagas · outbox and inbox over Kafka", { size: 24.5, weight: 400, fill: C.muted, anchor: "start" }));
{
  const LX = 1430, LY = 40, LW = R - LX, LH = 160;
  add(`<rect x="${LX}" y="${LY}" width="${LW}" height="${LH}" rx="14" fill="${C.panel}" stroke="${C.cardLine}" stroke-width="1.5"/>`);
  const at = (col, row) => [LX + 26 + col * 220, LY + 38 + row * 44];
  const item = ([x, y], draw, label) => { draw(x, y); add(text(x + 42, y + 8, label, { size: 22, anchor: "start" })); };
  item(at(0, 0), (x, y) => add(role("api", x, y - 14, 28)), "HTTP API");
  item(at(1, 0), (x, y) => add(role("worker", x, y - 14, 28)), "background worker");
  item(at(0, 1), (x, y) => add(logo("pg", x + 14, y, 16)), "data store or partner");
  item(at(0, 2), (x, y) => add(line([[x - 4, y], [x + 30, y]])), "request");
  item(at(1, 2), (x, y) => add(line([[x - 4, y], [x + 30, y]], { dash: "6 5" })), "events, sign-in keys");
}

// Top row: client apps → the edge (gateway, identity)
const TY = 270, TH = 280;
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

// Microservices: the services grid, then the event bus
const MY = 630, GX = L + 50, G = 22, CW = (FW - 100 - 2 * G) / 3;
const rowsH = [300, 300, 250];
const GY = MY + 72;
const PX = GX - 20, PY = GY - 20, PW = 3 * CW + 2 * G + 40, PHt = rowsH.reduce((a, b) => a + b) + 2 * G + 40;
const KY = PY + PHt + 64, KH = 130;
const MH = KY + KH + 40 - MY;
frame(L, MY, FW, MH, "Microservices");
add(line([[GWX + GWW / 2, CY0 + CHt], [GWX + GWW / 2, PY - 4]]));
add(line([[IDX + IDW / 2, CY0 + CHt], [IDX + IDW / 2, PY - 4]], { dash: "7 6" }));
add(text(IDX + IDW / 2 + 12, MY - 24, "JWKS", { size: 19, fill: C.muted, anchor: "start" }));
add(`<rect x="${PX}" y="${PY}" width="${PW}" height="${PHt}" rx="18" fill="${C.panel}"/>`);
const rowY = (r) => GY + rowsH.slice(0, r).reduce((a, b) => a + b, 0) + r * G;
const at = (c, r) => [GX + c * (CW + G), rowY(r)];
// The middle row holds four services: Payout beside Partners, the partners it reaches over Kafka.
const CW4 = (3 * CW - G) / 4, at4 = (c, r) => [GX + c * (CW4 + G), rowY(r)];
service(...at(0, 0), 2 * CW + G, rowsH[0], {
  title: "KYC", tech: "dotnet", apis: ["API", "Worker"], cols: 3,
  stores: [["pg", "PostgreSQL"], ["esdb", "EventStoreDB"], ["mongo", "MongoDB"], ["es", "Elasticsearch"], ["redis", "Redis"], ["ch", "ClickHouse"], ["minio", "MinIO"]],
});
service(...at(2, 0), CW, rowsH[0], { title: "Wallet", tech: "dotnet", apis: ["API", "Worker"], stores: [["pg", "PostgreSQL"]] });
service(...at4(0, 1), CW4, rowsH[1], { title: "Payout", tech: "dotnet", apis: ["API", "Worker"], stores: [["pg", "PostgreSQL"]], apiW: 150, storeW: 200 });
service(...at4(1, 1), CW4, rowsH[1], { title: "Partners", tech: "dotnet", apis: ["Worker"], stores: [["pg", "PostgreSQL"], ["card", "Card (fake)"], ["bank", "Bank (fake)"]], apiW: 150, storeW: 200 });
service(...at4(2, 1), CW4, rowsH[1], { title: "Screening", tech: "dotnet", apis: ["API", "Worker"], stores: [["pg", "PostgreSQL"], ["es", "Elasticsearch"]], apiW: 146, storeW: 212 });
service(...at4(3, 1), CW4, rowsH[1], { title: "Accounting", tech: "dotnet", apis: ["API", "Worker"], stores: [["pg", "PostgreSQL"]], apiW: 150, storeW: 200 });
service(...at(0, 2), CW, rowsH[2], { title: "Notification", tech: "dotnet", apis: ["Worker"], stores: [["pg", "PostgreSQL"], ["mail", "SMTP sandbox"]] });
service(...at(1, 2), CW, rowsH[2], { title: "Realtime", tech: "go", apis: [["hub", "WebSocket"]], stores: [["kafka", "Owners topic"]], apiW: 196 });
service(...at(2, 2), CW, rowsH[2], { title: "Audit & Analytics", tech: "go", apis: [["worker", "Audit"], ["api", "Analytics"]], stores: [["ch", "ClickHouse"]], apiW: 186 });

// Event bus band: name and rules on the left, the main topics on the right
card(PX, KY, PW, KH);
add(logo("kafka", PX + 72, KY + KH / 2, 44));
add(text(PX + 140, KY + 56, "Event Bus · Apache Kafka", { size: 30, weight: 700, anchor: "start" }));
add(text(PX + 140, KY + 94, "outbox → relay · inbox per consumer · keyed by aggregate id · DLQ per service", { size: 21, fill: C.muted, anchor: "start" }));
{
  const topics = ["kyc.customers", "wallet.events", "partners.* requests · results", "screening.requests · results", "payout.requests · results"];
  const ws = topics.map((t) => t.length * 11 + 38);
  // two rows of chips, right-aligned
  [[0, 1, 2], [3, 4]].forEach((pair, row) => {
    let tx = PX + PW - 24 - pair.reduce((a, i) => a + ws[i], 0) - 12;
    pair.forEach((i) => {
      const y = KY + 16 + row * 52;
      add(`<rect x="${tx}" y="${y}" width="${ws[i]}" height="44" rx="22" fill="#0c1624" stroke="${C.cardLine}" stroke-width="1.5"/>`);
      add(text(tx + ws[i] / 2, y + 29.5, topics[i], { size: 20, weight: 600 }));
      tx += ws[i] + 12;
    });
  });
}
for (let c = 0; c < 3; c++) {
  const xx = GX + c * (CW + G) + CW / 2;
  add(both([[xx, PY + PHt + 4], [xx, KY - 4]], { dash: "7 6" }));
}

// Observability and platform & delivery, side by side
const BH = 260, BW = (FW - 24) / 2, BY = MY + MH + 70, OY = BY + 92;
const spread = (x0, i) => x0 + 100 + i * (BW - 200) / 4;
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
tool(spread(PBX, 3), OY, "cdc", "Debezium", "CDC");
tool(spread(PBX, 4), OY, "k6", "k6", "load tests");

const H = BY + BH + 50;
const svg = `<svg xmlns="http://www.w3.org/2000/svg" viewBox="0 0 ${W} ${H}" width="${W}" height="${H}" role="img" aria-label="Digital Wallet reference architecture">
<title>Digital Wallet reference architecture</title>
<defs>
<marker id="chev" viewBox="0 0 14 14" refX="12" refY="7" markerWidth="16" markerHeight="16" orient="auto-start-reverse" markerUnits="userSpaceOnUse"><path d="M2 1.5 L12 7 L2 12.5" fill="none" stroke="${C.line}" stroke-width="2.2"/></marker>
</defs>
<rect width="${W}" height="${H}" fill="${C.bg}"/>
${P.join("\n")}
</svg>
`;
fs.writeFileSync(out, svg);
console.log("wrote", out, W + "x" + H);
