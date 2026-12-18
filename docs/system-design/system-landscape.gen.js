// Writes system-landscape.svg: a one-picture overview of the Digital Wallet System with the tools' logos.
// Regenerate: npm install simple-icons (in this folder or any parent), then
//   node system-landscape.gen.js system-landscape.svg
// Logos: Simple Icons (CC0). Debezium, Loki, PgBouncer and the fake partners are drawn glyphs, and so are the role
// icons of the components (API, worker, gateway routing, WebSocket hub, identity key).
const si = require("simple-icons");
const fs = require("fs");
const out = process.argv[2] || "system-landscape.svg";

const BRAND = {
  dotnet: si.siDotnet, go: si.siGo, kafka: si.siApachekafka, pg: si.siPostgresql, mongo: si.siMongodb,
  es: si.siElasticsearch, ch: si.siClickhouse, minio: si.siMinio, grafana: si.siGrafana,
  prom: si.siPrometheus, jaeger: si.siJaeger, otel: si.siOpentelemetry, next: si.siNextdotjs, flutter: si.siFlutter,
  docker: si.siDocker, esdb: si.siEventstore, gha: si.siGithubactions, k6: si.siK6,
};
const GLYPH = {
  redis: `<path d="M3 16.2l9 4 9-4v2.3l-9 4-9-4z" fill="#a41e11"/><path d="M3 11.2l9 4 9-4v2.3l-9 4-9-4z" fill="#c22b1f"/><path d="M12 2.5l9 4-9 4-9-4z" fill="#dc382d"/><path d="M3 6.5l9 4 9-4v2.3l-9 4-9-4z" fill="#dc382d"/><path d="M12 4.6l1 1.4h1.7l-1.3 1 .5 1.6-1.9-1-1.9 1 .5-1.6-1.3-1H11z" fill="#fff"/>`,
  cdc: `<path d="M4 8h12l-3-3M20 16H8l3 3" fill="none" stroke="#c2185b" stroke-width="2.2" stroke-linecap="round" stroke-linejoin="round"/>`,
  loki: `<path d="M5 6h14M5 10h10M5 14h14M5 18h8" stroke="#F46800" stroke-width="2.4" stroke-linecap="round"/>`,
  mail: `<rect x="3" y="6" width="18" height="13" rx="2" fill="none" stroke="#00ADD8" stroke-width="2"/><path d="M4 7l8 6 8-6" fill="none" stroke="#00ADD8" stroke-width="2" stroke-linejoin="round"/>`,
  bank: `<path d="M12 3l9 5H3z" fill="#5c6bc0"/><path d="M5 10v7M9.5 10v7M14.5 10v7M19 10v7" stroke="#5c6bc0" stroke-width="2.2"/><rect x="3" y="18" width="18" height="2.5" fill="#5c6bc0"/>`,
  card: `<rect x="2.5" y="5.5" width="19" height="13" rx="2.2" fill="none" stroke="#2e7d32" stroke-width="2"/><rect x="2.5" y="8.5" width="19" height="3" fill="#2e7d32"/><path d="M6 15h5" stroke="#2e7d32" stroke-width="2" stroke-linecap="round"/>`,
  key: `<circle cx="8" cy="12" r="4.2" fill="none" stroke="#e5486a" stroke-width="2.2"/><path d="M12 12h9M18 12v3.5M21 12v2.5" stroke="#e5486a" stroke-width="2.2" stroke-linecap="round"/>`,
  pool: `<ellipse cx="12" cy="6" rx="7" ry="2.6" fill="none" stroke="#336791" stroke-width="2"/><path d="M5 6v12c0 1.4 3.1 2.6 7 2.6s7-1.2 7-2.6V6M5 12c0 1.4 3.1 2.6 7 2.6s7-1.2 7-2.6" fill="none" stroke="#336791" stroke-width="2"/><path d="M1 12h3M20 12h3" stroke="#336791" stroke-width="2" stroke-linecap="round"/>`,
};

const ROLE = {
  api: `<path d="M8 6.5L2.5 12 8 17.5M16 6.5l5.5 5.5-5.5 5.5" fill="none" stroke="#8cc8ff" stroke-width="2.6" stroke-linecap="round" stroke-linejoin="round"/>`,
  worker: `<circle cx="12" cy="12" r="3" fill="none" stroke="#8cc8ff" stroke-width="2.4"/><circle cx="12" cy="12" r="7.6" fill="none" stroke="#8cc8ff" stroke-width="3.6" stroke-dasharray="3.1 2.86"/>`,
  route: `<path d="M2.5 12h6.5l5.5-6h6M9 12l5.5 6h6M17.5 3l3 3-3 3M17.5 15l3 3-3 3" fill="none" stroke="#8cc8ff" stroke-width="2.4" stroke-linecap="round" stroke-linejoin="round"/>`,
  hub: `<circle cx="12" cy="12" r="2.6" fill="#8cc8ff"/><path d="M7.5 7.5a6.4 6.4 0 000 9M16.5 7.5a6.4 6.4 0 010 9M4.4 4.4a10.7 10.7 0 000 15.2M19.6 4.4a10.7 10.7 0 010 15.2" fill="none" stroke="#8cc8ff" stroke-width="2.2" stroke-linecap="round"/>`,
  key: `<circle cx="8" cy="12" r="4.4" fill="none" stroke="#8cc8ff" stroke-width="2.4"/><path d="M12.4 12h9M18.4 12v3.6M21.4 12v2.6" stroke="#8cc8ff" stroke-width="2.4" stroke-linecap="round"/>`,
};
const role = (name, x, y, sz = 22) => `<g transform="translate(${x} ${y}) scale(${sz / 24})">${ROLE[name]}</g>`;
const C = { bg: "#0f1b2d", card: "#1c2d45", cardLine: "#2b4262", panel: "#152338", text: "#eef3f9", muted: "#9db0c7", line: "#c9d5e3", dim: "#3e5a7d" };
const F = `font-family="'Segoe UI', 'Helvetica Neue', Helvetica, Arial, sans-serif"`;
const esc = (s) => s.replace(/&/g, "&amp;").replace(/</g, "&lt;").replace(/>/g, "&gt;");
const P = [];
const add = (s) => P.push(s);

function logo(name, cx, cy, r) {
  const sz = r * 1.2, s = sz / 24;
  const inner = BRAND[name] ? `<path d="${BRAND[name].path}" fill="#${BRAND[name].hex}"/>` : GLYPH[name];
  return `<circle cx="${cx}" cy="${cy}" r="${r}" fill="#f5f8fc"/><g transform="translate(${cx - sz / 2} ${cy - sz / 2}) scale(${s})">${inner}</g>`;
}
function text(x, y, t, { size = 18, weight = 500, fill = C.text, anchor = "middle" } = {}) {
  return `<text x="${x}" y="${y}" ${F} font-size="${size}" font-weight="${weight}" fill="${fill}" text-anchor="${anchor}">${esc(t)}</text>`;
}
const line = (pts, { dash = "", head = true, color = C.line, w = 2 } = {}) =>
  `<path d="M${pts.map((p) => p.join(" ")).join(" L")}" fill="none" stroke="${color}" stroke-width="${w}"${dash ? ` stroke-dasharray="${dash}"` : ""}${head ? ` marker-end="url(#chev)"` : ""}/>`;
const both = (pts, opts = {}) => line(pts, opts).replace("/>", ` marker-start="url(#chev)"/>`);

// Outlined group with its title set into the top edge (eShop style).
function frame(x, y, w, h, title, size = 30) {
  add(`<rect x="${x}" y="${y}" width="${w}" height="${h}" rx="22" fill="none" stroke="#4f78a8" stroke-width="2.5"/>`);
  const tw = title.length * size * 0.53 + 36;
  add(`<rect x="${x + w / 2 - tw / 2}" y="${y - 6}" width="${tw}" height="12" fill="${C.bg}"/>`);
  add(text(x + w / 2, y + size * 0.36, title, { size, weight: 600 }));
}
function card(x, y, w, h, fill = C.card) {
  add(`<rect x="${x}" y="${y}" width="${w}" height="${h}" rx="14" fill="${fill}" stroke="${C.cardLine}"/>`);
}
const PH = 46; // pill height
function apiPill(x, y, w, spec) {
  const [ic, label] = Array.isArray(spec) ? spec : [/worker/i.test(spec) ? "worker" : "api", spec];
  add(`<rect x="${x}" y="${y}" width="${w}" height="${PH}" rx="9" fill="#1d3a5f" stroke="#5b9be0" stroke-width="1.6"/>`);
  add(role(ic, x + 13, y + (PH - 22) / 2));
  add(text(x + 45, y + PH / 2 + 6.5, label, { size: 18, weight: 600, fill: "#ffffff", anchor: "start" }));
}
function storePill(x, y, w, icon, label) {
  add(`<rect x="${x}" y="${y}" width="${w}" height="${PH}" rx="9" fill="#0c1624" stroke="${C.cardLine}"/>`);
  add(logo(icon, x + 25, y + PH / 2, 15));
  add(text(x + 48, y + PH / 2 + 6, label, { size: 17, weight: 600, fill: "#ffffff", anchor: "start" }));
}

// A service card: title (with runtime logo), then API/worker pills → data stores.
function service(x, y, w, h, s) {
  card(x, y, w, h);
  const tw = s.title.length * 23 * 0.55;
  add(logo(s.tech, x + w / 2 - tw / 2 - 26, y + 38, 16));
  add(text(x + w / 2 + 6, y + 46, s.title, { size: 23, weight: 700 }));
  const step = 58, body = y + 70, bodyH = h - 70 - 22;
  const apiW = s.apiW || 150, storeW = s.storeW || 200, cols = s.cols || 1, gap = 12;
  const sRows = Math.ceil(s.stores.length / cols);
  const ay0 = body + (bodyH - (s.apis.length * step - (step - PH))) / 2;
  const sy0 = body + (bodyH - (sRows * step - (step - PH))) / 2;
  const ax = x + 26, sx = x + w - 26 - cols * storeW - (cols - 1) * gap;
  s.apis.forEach((a, i) => apiPill(ax, ay0 + i * step, apiW, a));
  s.stores.forEach(([ic, lb], i) => storePill(sx + (i % cols) * (storeW + gap), sy0 + Math.floor(i / cols) * step, storeW, ic, lb));
  const aY = s.apis.map((_, i) => ay0 + i * step + PH / 2);
  const sY = [...Array(sRows)].map((_, r) => sy0 + r * step + PH / 2);
  if (cols > 1) {
    const gx = sx - 12;
    add(`<rect x="${gx}" y="${sy0 - 12}" width="${cols * storeW + (cols - 1) * gap + 24}" height="${sRows * step - (step - PH) + 24}" rx="12" fill="none" stroke="${C.dim}" stroke-dasharray="6 5"/>`);
    aY.forEach((yy) => add(line([[ax + apiW, yy], [gx - 3, yy]])));
    return;
  }
  const mx = ax + apiW + (sx - ax - apiW) / 2;
  if (aY.length === 1 && sY.length === 1) return add(line([[ax + apiW, aY[0]], [sx - 3, sY[0]]]));
  aY.forEach((yy) => add(line([[ax + apiW, yy], [mx, yy]], { head: false })));
  const all = [...aY, ...sY];
  add(line([[mx, Math.min(...all)], [mx, Math.max(...all)]], { head: false }));
  sY.forEach((yy) => add(line([[mx, yy], [sx - 3, yy]])));
}

// A tool in the bottom bands: logo, name, caption.
function tool(cx, cy, icon, name, sub) {
  add(logo(icon, cx, cy, 32));
  add(text(cx, cy + 64, name, { size: 19, weight: 600 }));
  add(text(cx, cy + 90, sub, { size: 15.5, fill: C.muted }));
}

// ---------------------------------------------------------------- layout
const W = 2560, H = 1580;
add(`<rect width="${W}" height="${H}" fill="${C.bg}"/>`);
add(`<text x="80" y="140" ${F} font-size="84" font-weight="600" fill="#ffffff">Digital Wallet <tspan fill="#9fcdf0">reference architecture</tspan></text>`);
add(text(84, 196, "Microservices on .NET 10 and Go · DDD · Clean Architecture · CQRS · event sourcing · sagas · transactional outbox and inbox over Kafka", { size: 25, weight: 400, fill: C.muted, anchor: "start" }));

// Legend
{
  const LX = 1830, LY = 150;
  add(`<rect x="${LX}" y="${LY - 34}" width="650" height="98" rx="14" fill="${C.panel}" stroke="${C.cardLine}"/>`);
  add(role("api", LX + 22, LY - 18)); add(text(LX + 54, LY, "HTTP API", { size: 17, anchor: "start" }));
  add(role("worker", LX + 190, LY - 18)); add(text(LX + 222, LY, "background worker", { size: 17, anchor: "start" }));
  add(logo("pg", LX + 434, LY - 7, 14)); add(text(LX + 456, LY, "data store / partner", { size: 17, anchor: "start" }));
  add(line([[LX + 22, LY + 36], [LX + 80, LY + 36]])); add(text(LX + 94, LY + 42, "request", { size: 17, anchor: "start" }));
  add(line([[LX + 190, LY + 36], [LX + 248, LY + 36]], { dash: "7 6" })); add(text(LX + 262, LY + 42, "events · sign-in · keys", { size: 17, anchor: "start" }));
}

// Client apps
frame(80, 300, 300, 680, "Client Apps");
const client = (y, icon, name, sub) => {
  card(115, y, 230, 270);
  add(logo(icon, 230, y + 95, 42));
  add(text(230, y + 182, name, { size: 22, weight: 600 }));
  add(text(230, y + 212, sub, { size: 16.5, fill: C.muted }));
};
client(350, "next", "Web App", "Next.js");
client(670, "flutter", "Mobile App", "Flutter · Android, iOS");

// Microservices frame (services grid, then the event bus underneath)
const MX = 440, MY = 260, MW = 2040, MH = 980;
frame(MX, MY, MW, MH, "Microservices");

// Edge: gateway and identity
const EX = 480, EW = 270;
card(EX, 330, EW, 300);
add(logo("dotnet", EX + EW / 2, 395, 36));
add(text(EX + EW / 2, 470, "API Gateway", { size: 22, weight: 600 }));
apiPill(EX + 35, 495, EW - 70, ["route", "YARP"]);
add(text(EX + EW / 2, 580, "routing · rate limits · CORS", { size: 16, fill: C.muted }));
add(text(EX + EW / 2, 604, "correlation and trace context", { size: 16, fill: C.muted }));

card(EX, 670, EW, 320);
add(logo("go", EX + EW / 2, 730, 32));
add(text(EX + EW / 2, 798, "Identity", { size: 22, weight: 600 }));
apiPill(EX + 35, 820, EW - 70, ["key", "Chabi"]);
storePill(EX + 35, 878, EW - 70, "pg", "PostgreSQL");
add(text(EX + EW / 2, 962, "RS512 JWTs, verified locally", { size: 16, fill: C.muted }));

// Clients → edge
add(line([[345, 485], [EX - 4, 485]]));
add(line([[345, 805], [410, 805], [410, 485]], { head: false }));
add(line([[410, 805], [EX - 4, 805]], { dash: "7 6" }));
add(text(418, 830, "sign-in", { size: 15, fill: C.muted, anchor: "start" }));

// Services grid on a subtle panel
const GX = 810, GY = 330, CW = 520, CH = 206, G = 24;
const PX = GX - 20, PY = GY - 20, PW = 3 * CW + 2 * G + 40, PHt = 3 * CH + 2 * G + 40;
add(`<rect x="${PX}" y="${PY}" width="${PW}" height="${PHt}" rx="18" fill="${C.panel}"/>`);
const at = (c, r) => [GX + c * (CW + G), GY + r * (CH + G)];
service(...at(0, 0), 2 * CW + G, CH, {
  title: "KYC", tech: "dotnet", apis: ["API", "Worker"], cols: 4, storeW: 190,
  stores: [["pg", "PostgreSQL"], ["esdb", "EventStoreDB"], ["mongo", "MongoDB"], ["es", "Elasticsearch"], ["redis", "Redis"], ["ch", "ClickHouse"], ["minio", "MinIO"]],
});
service(...at(2, 0), CW, CH, { title: "Wallet", tech: "dotnet", apis: ["API", "Worker"], stores: [["pg", "PostgreSQL"], ["card", "Card gateway"]] });
service(...at(0, 1), CW, CH, { title: "Payout", tech: "dotnet", apis: ["API", "Worker"], stores: [["pg", "PostgreSQL"], ["bank", "Bank (fake)"]] });
service(...at(1, 1), CW, CH, { title: "Screening", tech: "dotnet", apis: ["API", "Worker"], stores: [["pg", "PostgreSQL"], ["es", "Elasticsearch"]] });
service(...at(2, 1), CW, CH, { title: "Accounting", tech: "dotnet", apis: ["API", "Worker"], stores: [["pg", "PostgreSQL"]] });
service(...at(0, 2), CW, CH, { title: "Notification", tech: "dotnet", apis: ["Worker"], stores: [["pg", "PostgreSQL"], ["mail", "SMTP sandbox"]] });
service(...at(1, 2), CW, CH, { title: "Realtime", tech: "go", apis: [["hub", "WebSocket hub"]], stores: [["kafka", "Owners topic"]], apiW: 200 });
service(...at(2, 2), CW, CH, { title: "Audit & Analytics", tech: "go", apis: [["worker", "Audit"], ["api", "Analytics"]], stores: [["ch", "ClickHouse"]], apiW: 160 });

// Edge → services
add(line([[EX + EW, 485], [PX - 4, 485]]));
add(line([[EX + EW, 805], [PX - 4, 805]], { dash: "7 6" }));
add(text(EX + EW + 10, 795, "JWKS", { size: 15, fill: C.muted, anchor: "start" }));

// Event bus: a band under the services; every service publishes through its outbox and consumes behind its inbox
const KX = PX, KW = PW, KY = PY + PHt + 64, KH = 120;
card(KX, KY, KW, KH);
add(logo("kafka", KX + 70, KY + KH / 2, 36));
add(text(KX + 128, KY + 52, "Event Bus · Apache Kafka", { size: 24, weight: 700, anchor: "start" }));
add(text(KX + 128, KY + 86, "outbox → relay · inbox per consumer · keyed by aggregate id · DLQ per service", { size: 17, fill: C.muted, anchor: "start" }));
const topics = ["kyc.customers", "wallet.events", "screening.requests · results", "payout.requests · results"];
let tx = KX + KW - 24;
for (const t of topics.slice().reverse()) {
  const w = t.length * 8.6 + 34; tx -= w;
  add(`<rect x="${tx}" y="${KY + KH / 2 - 21}" width="${w}" height="42" rx="21" fill="#0c1624" stroke="${C.cardLine}"/>`);
  add(text(tx + w / 2, KY + KH / 2 + 6, t, { size: 16, weight: 600 }));
  tx -= 12;
}
for (let c = 0; c < 3; c++) {
  const xx = GX + c * (CW + G) + CW / 2;
  add(both([[xx, PY + PHt + 4], [xx, KY - 4]], { dash: "7 6" }));
}

// Observability
const BY = MY + MH + 60, BH = 232;
frame(80, BY, 1150, BH, "Observability", 28);
const OY = BY + 95;
tool(210, OY, "otel", "OpenTelemetry", "OTLP collector");
add(`<rect x="340" y="${BY + 36}" width="660" height="${BH - 62}" rx="14" fill="none" stroke="${C.dim}" stroke-dasharray="6 5"/>`);
tool(450, OY, "jaeger", "Jaeger", "traces");
tool(670, OY, "prom", "Prometheus", "metrics · alerts");
tool(890, OY, "loki", "Loki", "logs");
tool(1110, OY, "grafana", "Grafana", "dashboards");
add(line([[250, OY], [336, OY]]));
add(line([[1004, OY], [1070, OY]]));

// Platform and delivery
frame(1290, BY, 1190, BH, "Platform & Delivery", 28);
tool(1420, OY, "docker", "Docker Compose", "one command, overlays");
tool(1660, OY, "gha", "GitHub Actions", "CI per service, E2E");
tool(1890, OY, "pool", "PgBouncer", "transaction pooling");
tool(2120, OY, "cdc", "Debezium", "CDC on Kafka Connect");
tool(2350, OY, "k6", "k6", "smoke and load tests");

const svg = `<svg xmlns="http://www.w3.org/2000/svg" viewBox="0 0 ${W} ${H}" width="${W}" height="${H}" role="img" aria-label="Digital Wallet reference architecture">
<title>Digital Wallet reference architecture</title>
<defs>
<marker id="chev" viewBox="0 0 14 14" refX="12" refY="7" markerWidth="14" markerHeight="14" orient="auto-start-reverse" markerUnits="userSpaceOnUse"><path d="M2 1.5 L12 7 L2 12.5" fill="none" stroke="${C.line}" stroke-width="2"/></marker>
</defs>
${P.join("\n")}
</svg>
`;
fs.writeFileSync(out, svg);
console.log("wrote", out);
