// Generates docs/system-design/system-landscape.svg: an eShop-style overview with tool logos (Simple Icons, CC0).
// Regenerate: npm install simple-icons (in a scratch folder), then: node system-landscape.gen.js system-landscape.svg
const si = require("simple-icons");
const fs = require("fs");
const out = process.argv[2];

const ICON = {
  dotnet: si.siDotnet, go: si.siGo, kafka: si.siApachekafka, pg: si.siPostgresql, mongo: si.siMongodb,
  es: si.siElasticsearch, redis: si.siRedis, ch: si.siClickhouse, minio: si.siMinio, grafana: si.siGrafana,
  prom: si.siPrometheus, jaeger: si.siJaeger, otel: si.siOpentelemetry, next: si.siNextdotjs, flutter: si.siFlutter,
  docker: si.siDocker, esdb: si.siEventstore, mail: null, cdc: null, loki: null, bank: null, card: null, key: null, ws: null,
};
// Hand-drawn glyphs (24x24) for tools without a Simple Icons mark.
const GLYPH = {
  cdc: `<path d="M4 8h12l-3-3M20 16H8l3 3" fill="none" stroke="#c2185b" stroke-width="2.2" stroke-linecap="round" stroke-linejoin="round"/><circle cx="19" cy="8" r="2" fill="#c2185b"/><circle cx="5" cy="16" r="2" fill="#c2185b"/>`,
  loki: `<path d="M5 6h14M5 10h10M5 14h14M5 18h8" stroke="#F46800" stroke-width="2.2" stroke-linecap="round"/>`,
  mail: `<rect x="3" y="6" width="18" height="13" rx="2" fill="none" stroke="#00ADD8" stroke-width="2"/><path d="M4 7l8 6 8-6" fill="none" stroke="#00ADD8" stroke-width="2" stroke-linejoin="round"/>`,
  bank: `<path d="M12 3l9 5H3z" fill="#5c6bc0"/><path d="M5 10v7M9.5 10v7M14.5 10v7M19 10v7" stroke="#5c6bc0" stroke-width="2.2"/><rect x="3" y="18" width="18" height="2.5" fill="#5c6bc0"/>`,
  card: `<rect x="2.5" y="5.5" width="19" height="13" rx="2.2" fill="none" stroke="#2e7d32" stroke-width="2"/><rect x="2.5" y="8.5" width="19" height="3" fill="#2e7d32"/><path d="M6 15h5" stroke="#2e7d32" stroke-width="2" stroke-linecap="round"/>`,
  key: `<circle cx="8" cy="12" r="4.2" fill="none" stroke="#e5486a" stroke-width="2.2"/><path d="M12 12h9M18 12v3.5M21 12v2.5" stroke="#e5486a" stroke-width="2.2" stroke-linecap="round"/>`,
  ws: `<path d="M13 2L5 14h6l-1 8 8-12h-6z" fill="#00ADD8"/>`,
  route: `<circle cx="5" cy="12" r="2.4" fill="#512BD4"/><path d="M7 12h5M12 12l7-6M12 12l7 6M12 12h7" stroke="#512BD4" stroke-width="2" stroke-linecap="round"/>`,
};

const esc = (s) => s.replace(/&/g, "&amp;").replace(/</g, "&lt;").replace(/>/g, "&gt;");
const F = `font-family="'Segoe UI', 'Helvetica Neue', Helvetica, Arial, sans-serif"`;
const parts = [];
const add = (s) => parts.push(s);

// A logo in a white circle, centred at (cx, cy).
function logo(name, cx, cy, r = 14) {
  let inner;
  const sz = r * 1.25, s = sz / 24;
  if (ICON[name]) inner = `<path d="${ICON[name].path}" fill="#${ICON[name].hex}"/>`;
  else inner = GLYPH[name];
  return `<circle cx="${cx}" cy="${cy}" r="${r}" fill="#f4f7fb"/>` +
    `<g transform="translate(${cx - sz / 2} ${cy - sz / 2}) scale(${s})">${inner}</g>`;
}
function text(x, y, t, { size = 15, weight = 500, fill = "#e8eef6", anchor = "middle", opacity = 1 } = {}) {
  return `<text x="${x}" y="${y}" ${F} font-size="${size}" font-weight="${weight}" fill="${fill}" text-anchor="${anchor}"${opacity < 1 ? ` opacity="${opacity}"` : ""}>${esc(t)}</text>`;
}
function frame(x, y, w, h, title, { stroke = "#8ec5ee", titleSize = 24, icon } = {}) {
  // eShop-style frame: rounded outline, title sitting in a gap of the top edge.
  const tw = title.length * titleSize * 0.52 + (icon ? 44 : 24);
  const tx = x + w / 2 - tw / 2;
  add(`<rect x="${x}" y="${y}" width="${w}" height="${h}" rx="18" fill="none" stroke="${stroke}" stroke-width="2.5"/>`);
  add(`<rect x="${tx}" y="${y - 8}" width="${tw}" height="16" fill="#0d1727"/>`);
  if (icon) {
    add(logo(icon, tx + 22, y, 15));
    add(text(tx + 44, y + titleSize * 0.36, title, { size: titleSize, weight: 600, anchor: "start" }));
  } else add(text(x + w / 2, y + titleSize * 0.36, title, { size: titleSize, weight: 600 }));
}
function panel(x, y, w, h) {
  add(`<rect x="${x}" y="${y}" width="${w}" height="${h}" rx="12" fill="#1a2a40" stroke="#2a3f5c" stroke-width="1"/>`);
}
function apiPill(x, y, w, label) {
  add(`<rect x="${x}" y="${y}" width="${w}" height="34" rx="6" fill="url(#pill)"/>`);
  add(text(x + w / 2, y + 22.5, label, { size: 14.5, weight: 600, fill: "#0d1727" }));
}
function storePill(x, y, w, icon, label) {
  add(`<rect x="${x}" y="${y}" width="${w}" height="34" rx="6" fill="#0f1a2a" stroke="#2a3f5c"/>`);
  add(logo(icon, x + 19, y + 17, 12));
  add(text(x + 38, y + 22.5, label, { size: 14, weight: 500, anchor: "start" }));
}
const arrow = (x1, y1, x2, y2, { dash = "", color = "#cfd9e6", head = true } = {}) =>
  `<path d="M${x1} ${y1} L${x2} ${y2}" stroke="${color}" stroke-width="1.8" fill="none"${dash ? ` stroke-dasharray="${dash}"` : ""}${head ? ` marker-end="url(#chev)"` : ""}/>`;
const poly = (pts, { dash = "", color = "#cfd9e6", head = true } = {}) =>
  `<path d="M${pts.map((p) => p.join(" ")).join(" L")}" stroke="${color}" stroke-width="1.8" fill="none"${dash ? ` stroke-dasharray="${dash}"` : ""}${head ? ` marker-end="url(#chev)"` : ""}/>`;

// One service card: badge (tech), title, api pills → store pills, vertically centred rows.
function service(x, y, w, h, { title, tech, apis, stores, storeCols = 1, apiW = 150, storeW = 170, storeGap = 14 }) {
  panel(x, y, w, h);
  add(logo(tech, x + 24, y + 24, 12));
  add(text(x + w / 2, y + 30, title, { size: 19, weight: 600 }));
  const storeRows = Math.ceil(stores.length / storeCols);
  const rows = Math.max(apis.length, storeRows);
  const top = y + 48 + ((h - 58) - rows * 44) / 2;
  const ax = x + 20;
  const sx = x + w - 20 - storeCols * storeW - (storeCols - 1) * storeGap;
  const aTop = top + (rows - apis.length) * 22;
  apis.forEach((a, i) => apiPill(ax, aTop + i * 44, apiW, a));
  const sTop = top + (rows - storeRows) * 22;
  stores.forEach((s, i) => {
    const c = i % storeCols, r = Math.floor(i / storeCols);
    storePill(sx + c * (storeW + storeGap), sTop + r * 44, storeW, s[0], s[1]);
  });
  // connector: apis → bracket → stores
  const mx = (ax + apiW + sx) / 2;
  if (storeCols > 1) {
    const gx = sx - 10, gy = sTop - 10, gw = storeCols * storeW + (storeCols - 1) * storeGap + 20, gh = storeRows * 44 + 10;
    add(`<rect x="${gx}" y="${gy}" width="${gw}" height="${gh}" rx="10" fill="none" stroke="#3a5373" stroke-dasharray="5 4"/>`);
    apis.forEach((_, i) => { const yy = aTop + i * 44 + 17; add(arrow(ax + apiW, yy, gx - 3, yy)); });
    return;
  }
  const aMid = apis.map((_, i) => aTop + i * 44 + 17);
  const sMid = [...Array(storeRows)].map((_, r) => sTop + r * 44 + 17);
  aMid.forEach((yy) => add(arrow(ax + apiW, yy, mx, yy, { head: false })));
  const ys = [...aMid, ...sMid];
  if (ys.length > 2 || aMid.length > 1 || sMid.length > 1) add(arrow(mx, Math.min(...ys), mx, Math.max(...ys), { head: false }));
  sMid.forEach((yy) => add(arrow(mx, yy, sx - 3, yy)));
}

// ---------- layout ----------
const W = 1780, H = 1560;
add(`<rect width="${W}" height="${H}" fill="#0d1727"/>`);
add(`<text x="70" y="118" ${F} font-size="64" font-weight="600" fill="#ffffff">Digital Wallet <tspan fill="#9fcbee">system</tspan></text>`);
add(text(72, 160, ".NET 10 and Go microservices · DDD · CQRS · sagas · outbox / inbox over Kafka · one Docker Compose command", { size: 19, weight: 400, fill: "#9fb3c8", anchor: "start" }));

// Client apps
frame(50, 330, 270, 520, "Client Apps");
panel(80, 380, 210, 200);
add(logo("next", 185, 440, 26));
add(text(185, 500, "Web app", { size: 18, weight: 600 }));
add(text(185, 524, "Next.js · :13080", { size: 14, fill: "#9fb3c8" }));
panel(80, 610, 210, 200);
add(logo("flutter", 185, 670, 26));
add(text(185, 730, "Mobile app", { size: 18, weight: 600 }));
add(text(185, 754, "Flutter · Android / iOS", { size: 14, fill: "#9fb3c8" }));

// Compose frame
const CX = 370, CY = 220, CW = 1370, CH = 1300;
add(`<rect x="${CX}" y="${CY}" width="${CW}" height="${CH}" rx="22" fill="none" stroke="url(#frame)" stroke-width="3"/>`);
add(`<rect x="${CX + CW / 2 - 140}" y="${CY - 10}" width="280" height="20" fill="#0d1727"/>`);
add(text(CX + CW / 2, CY + 10, "Docker Compose", { size: 28, weight: 600 }));
add(logo("docker", CX + 44, CY + 46, 16));
add(text(CX + 70, CY + 53, "devops/scripts/up.sh all", { size: 17, weight: 500, anchor: "start" }));

// Edge column
const EX = 410, EW = 230;
panel(EX, 330, EW, 230);
add(text(EX + EW / 2, 362, "API Gateway", { size: 19, weight: 600 }));
add(logo("dotnet", EX + EW / 2, 410, 24));
apiPill(EX + 25, 450, EW - 50, "YARP · :18090");
add(text(EX + EW / 2, 512, "routes · rate limits", { size: 13.5, fill: "#9fb3c8" }));
add(text(EX + EW / 2, 532, "trace context · CORS", { size: 13.5, fill: "#9fb3c8" }));

panel(EX, 590, EW, 250);
add(text(EX + EW / 2, 622, "Identity (Chabi)", { size: 19, weight: 600 }));
add(logo("go", EX + EW / 2 - 22, 668, 20));
add(logo("key", EX + EW / 2 + 22, 668, 20));
apiPill(EX + 25, 704, EW - 50, "Chabi · :18080");
storePill(EX + 25, 750, EW - 50, "pg", "identity DB");
add(text(EX + EW / 2, 810, "RS512 JWT · APIs verify", { size: 13.5, fill: "#9fb3c8" }));
add(text(EX + EW / 2, 828, "locally against JWKS", { size: 13.5, fill: "#9fb3c8" }));

// Clients → gateway / identity
add(poly([[290, 480], [340, 480], [340, 445], [EX - 4, 445]]));
add(poly([[290, 710], [340, 710], [340, 445]], { head: false }));
add(poly([[340, 710], [340, 760], [EX - 4, 760]], { dash: "6 5" }));
add(text(348, 780, "sign-in", { size: 12.5, fill: "#9fb3c8", anchor: "start" }));

// Services grid
const SX = 690, COL = 405, GAP = 16;
const bus = SX - 22; // gateway fan-out line
const rows = [];
// KYC (wide)
const kycY = 330, kycH = 248;
service(SX, kycY, COL * 2 + GAP, kycH, {
  title: "KYC Service", tech: "dotnet",
  apis: ["KYC.API · :8080", "KYC.Worker"], apiW: 190,
  stores: [["pg", "PostgreSQL · write"], ["esdb", "EventStoreDB"], ["mongo", "MongoDB · read"], ["es", "Elasticsearch"],
    ["redis", "DistCache / Redis"], ["ch", "ClickHouse"], ["minio", "MinIO · documents"]],
  storeCols: 2, storeW: 205,
});
rows.push(kycY + 64);
const cards = [
  [{ title: "Wallet Service", tech: "dotnet", apis: ["Wallet.API · :18081", "Wallet.Worker"], stores: [["pg", "PostgreSQL"], ["card", "Fake card gateway"]] },
   { title: "Payout Service", tech: "dotnet", apis: ["Payout.API · :18083", "Payout.Worker"], stores: [["pg", "PostgreSQL"], ["bank", "Fake bank"]] }],
  [{ title: "Screening Service", tech: "dotnet", apis: ["Screening.API · :18082", "Screening.Worker"], stores: [["pg", "PostgreSQL"], ["es", "Elasticsearch"], ["cdc", "Debezium CDC"]] },
   { title: "Accounting Service", tech: "dotnet", apis: ["Accounting.API · :18087", "Accounting.Worker"], stores: [["pg", "PostgreSQL · ledger"]] }],
  [{ title: "Notification Service", tech: "dotnet", apis: ["Notification.Worker"], stores: [["pg", "PostgreSQL · inbox"], ["mail", "SMTP sandbox"]] },
   { title: "Realtime Service", tech: "go", apis: ["WebSocket · :18086"], stores: [["kafka", "realtime.owners"]] }],
  [{ title: "Audit Service", tech: "go", apis: ["Audit API · :8090"], stores: [["ch", "ClickHouse · audit"]] },
   { title: "Analytics Service", tech: "go", apis: ["Analytics API · :18085"], stores: [["ch", "ClickHouse · facts"]] }],
];
let y = kycY + kycH + GAP;
for (const pair of cards) {
  const n = Math.max(...pair.map((c) => Math.max(c.apis.length, c.stores.length)));
  const h = 58 + n * 44 + 14;
  pair.forEach((c, i) => service(SX + i * (COL + GAP), y, COL, h, { apiW: 178, storeW: 180, ...c }));
  rows.push(y + 64);
  y += h + GAP;
}
const servicesBottom = y - GAP;

// Gateway → services fan-out
add(poly([[EX + EW, 445], [bus, 445]], { head: false }));
add(arrow(bus, rows[0], bus, rows[rows.length - 1], { head: false }));
rows.forEach((ry) => add(arrow(bus, ry, SX - 4, ry)));
add(arrow(bus, rows[0], SX - 4, rows[0]));

// Kafka event bus (right) with dashed links
const KX = 1584, KW = 130, KY = 700, KH = 222;
panel(KX - 12, KY - 12, KW + 24, KH + 24);
add(`<rect x="${KX}" y="${KY}" width="${KW}" height="${KH}" rx="10" fill="none" stroke="#8ec5ee" stroke-width="1.8"/>`);
add(text(KX + KW / 2, KY + 40, "Event Bus", { size: 19, weight: 600 }));
add(logo("kafka", KX + KW / 2, KY + 100, 30));
add(text(KX + KW / 2, KY + 160, "Apache Kafka", { size: 15, weight: 600 }));
add(text(KX + KW / 2, KY + 200, "DLQ per service", { size: 12.5, fill: "#9fb3c8" }));
add(text(KX + KW / 2, KY + 182, "outbox → inbox", { size: 12.5, fill: "#9fb3c8" }));
const busR = SX + 2 * COL + GAP + 22;
add(arrow(busR, rows[0], busR, rows[rows.length - 1], { dash: "6 5", head: false }));
rows.forEach((ry) => add(arrow(busR - 20, ry, busR, ry, { dash: "6 5", head: false })));
add(poly([[busR, KY + 105], [KX - 16, KY + 105]], { dash: "6 5" }));
add(`<path d="M${busR} ${KY + 105} l10 -6 M${busR} ${KY + 105} l10 6" stroke="#cfd9e6" stroke-width="1.8" fill="none"/>`);

// Observability strip
const OY = servicesBottom + 40, OH = 150;
panel(EX, OY, CX + CW - 40 - EX, OH);
add(text(EX + 30, OY + 36, "Observability", { size: 19, weight: 600, anchor: "start" }));
add(text(EX + 30, OY + 60, "every service exports OTLP", { size: 13.5, fill: "#9fb3c8", anchor: "start" }));
const obs = [["otel", "OpenTelemetry", "collector"], ["jaeger", "Jaeger", "traces"], ["prom", "Prometheus", "metrics · alerts"], ["loki", "Loki", "logs"], ["grafana", "Grafana", "dashboards · :13000"]];
const ox0 = EX + 330, ostep = 200;
add(`<rect x="${ox0 + ostep - 85}" y="${OY + 22}" width="${ostep * 2 + 170}" height="${OH - 38}" rx="10" fill="none" stroke="#3a5373" stroke-dasharray="5 4"/>`);
add(arrow(ox0 + 32, OY + 58, ox0 + ostep - 88, OY + 58));
add(arrow(ox0 + 3 * ostep + 85, OY + 58, ox0 + 4 * ostep + 40 - 32, OY + 58));
obs.forEach(([ic, name, sub], i) => {
  const ox = ox0 + i * ostep + (i === 4 ? 40 : 0);
  add(logo(ic, ox, OY + 58, 22));
  add(text(ox, OY + 106, name, { size: 15.5, weight: 600 }));
  add(text(ox, OY + 126, sub, { size: 13, fill: "#9fb3c8" }));
});

const svg = `<svg xmlns="http://www.w3.org/2000/svg" viewBox="0 0 ${W} ${OY + OH + 70}" width="${W}" height="${OY + OH + 70}" role="img" aria-label="Digital Wallet system: clients, gateway, identity, eight services with their data stores and tools, Kafka event bus and observability">
<title>Digital Wallet system overview</title>
<defs>
<linearGradient id="pill" x1="0" x2="1" y1="0" y2="0"><stop offset="0" stop-color="#a9d3f2"/><stop offset="1" stop-color="#cfa9e2"/></linearGradient>
<linearGradient id="frame" x1="0" x2="1" y1="0" y2="1"><stop offset="0" stop-color="#8ec5ee"/><stop offset="1" stop-color="#d7a6e6"/></linearGradient>
<marker id="chev" viewBox="0 0 12 12" refX="10" refY="6" markerWidth="12" markerHeight="12" orient="auto-start-reverse" markerUnits="userSpaceOnUse"><path d="M2 1 L10 6 L2 11" fill="none" stroke="#cfd9e6" stroke-width="1.8"/></marker>
</defs>
${parts.join("\n")}
</svg>`;
// Compose frame height follows the content.
fs.writeFileSync(out, svg.replace(`height="${CH}" rx="22"`, `height="${OY + OH + 30 - CY}" rx="22"`));
console.log("wrote", out);
