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
function text(x, y, t, { size = 20, weight = 500, fill = C.text, anchor = "middle" } = {}) {
  return `<text x="${x}" y="${y}" ${F} font-size="${size}" font-weight="${weight}" fill="${fill}" text-anchor="${anchor}">${esc(t)}</text>`;
}
const line = (pts, { dash = "", head = true, color = C.line, w = 2.4 } = {}) =>
  `<path d="M${pts.map((p) => p.join(" ")).join(" L")}" fill="none" stroke="${color}" stroke-width="${w}"${dash ? ` stroke-dasharray="${dash}"` : ""}${head ? ` marker-end="url(#chev)"` : ""}/>`;
const both = (pts, opts = {}) => line(pts, opts).replace("/>", ` marker-start="url(#chev)"/>`);

// Outlined group with its title set into the top edge (eShop style).
function frame(x, y, w, h, title, size = 30) {
  add(`<rect x="${x}" y="${y}" width="${w}" height="${h}" rx="20" fill="none" stroke="#4f78a8" stroke-width="2.5"/>`);
  const tw = title.length * size * 0.55 + 40;
  add(`<rect x="${x + w / 2 - tw / 2}" y="${y - 6}" width="${tw}" height="12" fill="${C.bg}"/>`);
  add(text(x + w / 2, y + size * 0.36, title, { size, weight: 700 }));
}
function card(x, y, w, h, fill = C.card) {
  add(`<rect x="${x}" y="${y}" width="${w}" height="${h}" rx="14" fill="${fill}" stroke="${C.cardLine}" stroke-width="1.5"/>`);
}
const PH = 56; // pill height
// A component (API, worker, hub...): dark pill, accent border, role icon, white text.
function apiPill(x, y, w, spec) {
  const [ic, label] = Array.isArray(spec) ? spec : [/worker/i.test(spec) ? "worker" : "api", spec];
  add(`<rect x="${x}" y="${y}" width="${w}" height="${PH}" rx="10" fill="#1d3a5f" stroke="#5b9be0" stroke-width="1.8"/>`);
  add(role(ic, x + 14, y + (PH - 28) / 2, 28));
  add(text(x + 54, y + PH / 2 + 8.5, label, { size: 24, weight: 600, fill: "#ffffff", anchor: "start" }));
}
// A data store or partner: brand logo, white text.
function storePill(x, y, w, icon, label) {
  add(`<rect x="${x}" y="${y}" width="${w}" height="${PH}" rx="10" fill="#0c1624" stroke="${C.cardLine}" stroke-width="1.5"/>`);
  add(logo(icon, x + 29, y + PH / 2, 19));
  add(text(x + 58, y + PH / 2 + 8, label, { size: 23.5, weight: 600, fill: "#ffffff", anchor: "start" }));
}
// A titled card with a runtime logo next to the title.
function cardTitle(x, y, w, tech, title, size = 29) {
  const tw = title.length * size * 0.56;
  add(logo(tech, x + w / 2 - tw / 2 - 26, y + 44, 19));
  add(text(x + w / 2 + 8, y + 54, title, { size, weight: 700 }));
}

// A service card: title, then its components → its data stores.
function service(x, y, w, h, s) {
  card(x, y, w, h);
  cardTitle(x, y, w, s.tech, s.title);
  const step = 68, body = y + 78, bodyH = h - 78 - 22, M = 22;
  const apiW = s.apiW || 172, storeW = s.storeW || 240, cols = s.cols || 1, gap = 12;
  const sRows = Math.ceil(s.stores.length / cols);
  const ay0 = body + (bodyH - (s.apis.length * step - (step - PH))) / 2;
  const sy0 = body + (bodyH - (sRows * step - (step - PH))) / 2;
  const ax = x + M, sx = x + w - M - cols * storeW - (cols - 1) * gap - (cols > 1 ? 12 : 0);
  s.apis.forEach((a, i) => apiPill(ax, ay0 + i * step, apiW, a));
  s.stores.forEach(([ic, lb], i) => storePill(sx + (i % cols) * (storeW + gap), sy0 + Math.floor(i / cols) * step, storeW, ic, lb));
  const aY = s.apis.map((_, i) => ay0 + i * step + PH / 2);
  const sY = [...Array(sRows)].map((_, r) => sy0 + r * step + PH / 2);
  if (cols > 1) {
    const gx = sx - 12;
    add(`<rect x="${gx}" y="${sy0 - 12}" width="${cols * storeW + (cols - 1) * gap + 24}" height="${sRows * step - (step - PH) + 24}" rx="12" fill="none" stroke="${C.dim}" stroke-width="1.5" stroke-dasharray="6 5"/>`);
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
  add(logo(icon, cx, cy, 38));
  add(text(cx, cy + 76, name, { size: 21, weight: 700 }));
  add(text(cx, cy + 105, sub, { size: 19.5, fill: C.muted }));
}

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
const rowsH = [300, 250, 250];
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
service(...at(0, 0), 2 * CW + G, rowsH[0], {
  title: "KYC", tech: "dotnet", apis: ["API", "Worker"], cols: 3,
  stores: [["pg", "PostgreSQL"], ["esdb", "EventStoreDB"], ["mongo", "MongoDB"], ["es", "Elasticsearch"], ["redis", "Redis"], ["ch", "ClickHouse"], ["minio", "MinIO"]],
});
service(...at(2, 0), CW, rowsH[0], { title: "Wallet", tech: "dotnet", apis: ["API", "Worker"], stores: [["pg", "PostgreSQL"], ["card", "Card gateway"]] });
service(...at(0, 1), CW, rowsH[1], { title: "Payout", tech: "dotnet", apis: ["API", "Worker"], stores: [["pg", "PostgreSQL"], ["bank", "Bank (fake)"]] });
service(...at(1, 1), CW, rowsH[1], { title: "Screening", tech: "dotnet", apis: ["API", "Worker"], stores: [["pg", "PostgreSQL"], ["es", "Elasticsearch"]] });
service(...at(2, 1), CW, rowsH[1], { title: "Accounting", tech: "dotnet", apis: ["API", "Worker"], stores: [["pg", "PostgreSQL"]] });
service(...at(0, 2), CW, rowsH[2], { title: "Notification", tech: "dotnet", apis: ["Worker"], stores: [["pg", "PostgreSQL"], ["mail", "SMTP sandbox"]] });
service(...at(1, 2), CW, rowsH[2], { title: "Realtime", tech: "go", apis: [["hub", "WebSocket"]], stores: [["kafka", "Owners topic"]], apiW: 196 });
service(...at(2, 2), CW, rowsH[2], { title: "Audit & Analytics", tech: "go", apis: [["worker", "Audit"], ["api", "Analytics"]], stores: [["ch", "ClickHouse"]], apiW: 186 });

// Event bus band: name and rules on the left, the main topics on the right
card(PX, KY, PW, KH);
add(logo("kafka", PX + 72, KY + KH / 2, 44));
add(text(PX + 140, KY + 56, "Event Bus · Apache Kafka", { size: 30, weight: 700, anchor: "start" }));
add(text(PX + 140, KY + 94, "outbox → relay · inbox per consumer · keyed by aggregate id · DLQ per service", { size: 21, fill: C.muted, anchor: "start" }));
{
  const topics = ["kyc.customers", "wallet.events", "screening.requests · results", "payout.requests · results"];
  const ws = topics.map((t) => t.length * 11 + 38);
  // two rows of two chips, right-aligned
  [[0, 1], [2, 3]].forEach((pair, row) => {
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
