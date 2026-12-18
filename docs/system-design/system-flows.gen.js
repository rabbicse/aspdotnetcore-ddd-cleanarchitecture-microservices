// Writes system-flows.svg: how work and data move through the Digital Wallet System, drawn as clusters.
//   1. Event flow: a "metro map": services (clustered by domain) are columns, Kafka topics are lanes; a mark shows
//      who publishes (arrow into the lane) and who consumes (arrow out of it), with the events a consumer keeps.
//   2. Workflows: the six core cases (docs/wallet/README.md) as step chains, each hop labelled HTTP or its topic.
//      Services never call each other: HTTP only from a client through the API gateway to an API, Kafka between
//      services (the fake card gateway and bank too: they are the Partners service), dotted for a step inside one
//      service (its own store).
//   3. Data flow inside the services: KYC's event-sourced write path, its cached read path, Screening's CDC index.
// Facts come from docs/events.md (topics and consumers) and the services' code. Same style as system-landscape.
// Regenerate: npm install simple-icons (in this folder or any parent), then
//   node system-flows.gen.js system-flows.svg
const fs = require("fs");
const { C, F, P, ROLE, add, role, logo, text, line, frame, card } = require("./diagram-kit");
const out = process.argv[2] || "system-flows.svg";

ROLE.user = `<circle cx="12" cy="7.6" r="4.2" fill="none" stroke="#8cc8ff" stroke-width="2.4"/><path d="M3.8 21c.8-4.6 4-7 8.2-7s7.4 2.4 8.2 7" fill="none" stroke="#8cc8ff" stroke-width="2.4" stroke-linecap="round"/>`;
const ACCENT = "#5b9be0", LANE = "#35577f";

// A node icon: a brand logo in a white disc, or a role icon in an accent disc.
function icon(name, cx, cy, r) {
  if (ROLE[name]) {
    add(`<circle cx="${cx}" cy="${cy}" r="${r}" fill="#1d3a5f" stroke="${ACCENT}" stroke-width="1.8"/>`);
    return add(role(name, cx - r * 0.62, cy - r * 0.62, r * 1.24));
  }
  add(logo(name, cx, cy, r));
}
// A titled cluster: an outlined group whose title sits in its top edge.
const cluster = (x, y, w, h, title, size = 24) => frame(x, y, w, h, title, size);

// ---------------------------------------------------------------- layout
const W = 2000, L = 60, R = W - 60, FW = R - L;
add(`<text x="${L}" y="112" ${F} font-size="70" font-weight="700" fill="#ffffff">Digital Wallet <tspan fill="#9fcdf0">how work and data flow</tspan></text>`);
add(text(L + 2, 170, "Services never call each other: they talk only through Kafka. HTTP is used only from a client, through the gateway, to an API.", { size: 24.5, weight: 400, fill: C.muted, anchor: "start" }));
{
  const LX = 1430, LY = 30, LW = R - LX, LH = 214;
  add(`<rect x="${LX}" y="${LY}" width="${LW}" height="${LH}" rx="14" fill="${C.panel}" stroke="${C.cardLine}" stroke-width="1.5"/>`);
  const row = (i) => LY + 38 + i * 44;
  pubMark(LX + 40, row(0) - 7); add(text(LX + 66, row(0), "publishes to the topic", { size: 21, anchor: "start" }));
  subMark(LX + 40, row(1) - 7); add(text(LX + 66, row(1), "consumes from the topic", { size: 21, anchor: "start" }));
  add(line([[LX + 22, row(2) - 7], [LX + 58, row(2) - 7]])); add(text(LX + 70, row(2), "HTTP · client → gateway → API", { size: 21, anchor: "start" }));
  add(line([[LX + 290, row(3) - 7], [LX + 326, row(3) - 7]], { dash: "10 7" })); add(text(LX + 338, row(3), "Kafka", { size: 21, anchor: "start" }));
  add(line([[LX + 22, row(3) - 7], [LX + 58, row(3) - 7]], { dash: "3 6" })); add(text(LX + 70, row(3), "inside one service", { size: 21, anchor: "start" }));
}

function pubMark(cx, cy) {
  add(`<circle cx="${cx}" cy="${cy}" r="15" fill="${ACCENT}"/>`);
  add(`<path d="M${cx} ${cy - 7}v12M${cx - 5.5} ${cy + 0.5}l5.5 5.5 5.5-5.5" fill="none" stroke="#ffffff" stroke-width="2.6" stroke-linecap="round" stroke-linejoin="round"/>`);
}
function subMark(cx, cy) {
  add(`<circle cx="${cx}" cy="${cy}" r="15" fill="#0c1624" stroke="${ACCENT}" stroke-width="2.4"/>`);
  add(`<path d="M${cx} ${cy + 7}v-12M${cx - 5.5} ${cy - 0.5}l5.5-5.5 5.5 5.5" fill="none" stroke="#8cc8ff" stroke-width="2.6" stroke-linecap="round" stroke-linejoin="round"/>`);
}

// ---------------------------------------------------------------- 1. event flow (metro map)
const S = [
  { id: "kyc", name: "KYC", tech: "dotnet" }, { id: "scr", name: "Screening", tech: "dotnet" },
  { id: "wal", name: "Wallet", tech: "dotnet" }, { id: "par", name: "Partners", tech: "dotnet" }, { id: "pay", name: "Payout", tech: "dotnet" },
  { id: "acc", name: "Accounting", tech: "dotnet" },
  { id: "not", name: "Notification", tech: "dotnet" }, { id: "rt", name: "Realtime", tech: "go" },
  { id: "aud", name: "Audit", tech: "go" }, { id: "ana", name: "Analytics", tech: "go" },
];
const DOMAINS = [["Onboarding", 0, 2], ["Money movement", 2, 6], ["Engagement", 6, 8], ["Insight", 8, 10]];
// topic → { key, pub, sub: { service: [label lines] } } (docs/events.md, "Topics")
const ALL = ["aud", "ana"];
const TOPICS = [
  { t: "kyc.customers", key: "customerId", pub: ["kyc"], sub: { kyc: ["projections"], scr: ["created,", "updated,", "deleted"], wal: ["verified"], not: ["rejected"], rt: ["verified,", "rejected,", "deleted"], aud: ["envelope only"], ana: ["all facts"] } },
  { t: "screening.requests", key: "transferId", pub: ["wal"], sub: { scr: [], acc: [] } },
  { t: "screening.results", key: "customerId or transferId", pub: ["scr"], sub: { kyc: ["customer results"], wal: ["transfer results"] } },
  { t: "partners.card-charge-requests", key: "topUpId", pub: ["wal"], sub: { par: ["card gateway"] } },
  { t: "partners.card-charge-results", key: "topUpId", pub: ["par"], sub: { wal: ["top-up answers"] } },
  { t: "wallet.events", key: "walletId", pub: ["wal"], sub: { acc: [], not: [], rt: [] } },
  { t: "payout.requests", key: "withdrawalId", pub: ["wal"], sub: { pay: [], acc: [] } },
  { t: "partners.bank-payment-requests", key: "payoutId", pub: ["pay"], sub: { par: ["bank"] } },
  { t: "partners.bank-payment-results", key: "payoutId", pub: ["par"], sub: { pay: ["bank answers"] } },
  { t: "payout.results", key: "withdrawalId", pub: ["pay"], sub: { wal: [], acc: [] } },
];
for (const tp of TOPICS) for (const a of ALL) if (!tp.sub[a]) tp.sub[a] = [];

const AY = 270, LABW = 390, X0 = L + 30 + LABW, COLW = (R - 30 - X0) / S.length;
const colX = (i) => X0 + COLW * i + COLW / 2;
const HEADY = AY + 70, HEADH = 116, LANE0 = HEADY + HEADH + 92, LSTEP = 112;
const AH = LANE0 + (TOPICS.length - 1) * LSTEP + 92 - AY;
cluster(L, AY, FW, AH, "Event flow · who publishes and who consumes each topic", 28);
for (const [title, a, b] of DOMAINS) {
  const x = X0 + a * COLW + 8, w = (b - a) * COLW - 16;
  cluster(x, HEADY - 24, w, HEADH + 40, title, 21);
}
S.forEach((s, i) => {
  const cx = colX(i), cw = COLW - 16;
  card(cx - cw / 2, HEADY, cw, HEADH - 10);
  add(logo(s.tech, cx, HEADY + 36, 20));
  add(text(cx, HEADY + 88, s.name, { size: 19, weight: 700 }));
});
// lanes, then each service's drop line, then the marks on top
TOPICS.forEach((tp, r) => {
  const y = LANE0 + r * LSTEP;
  add(`<path d="M${X0 - 10} ${y}H${R - 40}" stroke="${LANE}" stroke-width="6" stroke-linecap="round"/>`);
  add(`<rect x="${L + 30}" y="${y - 34}" width="${LABW - 20}" height="68" rx="12" fill="#0c1624" stroke="${C.cardLine}" stroke-width="1.5"/>`);
  add(logo("kafka", L + 64, y, 17));
  add(text(L + 92, y - 4, tp.t, { size: tp.t.length > 22 ? 18.5 : 21, weight: 700, anchor: "start" }));
  add(text(L + 92, y + 22, "key: " + tp.key, { size: 17, fill: C.muted, anchor: "start" }));
});
S.forEach((s, i) => {
  let last = -1;
  TOPICS.forEach((tp, r) => { if (tp.pub.includes(s.id) || tp.sub[s.id]) last = r; });
  if (last >= 0) add(`<path d="M${colX(i)} ${HEADY + HEADH - 10}V${LANE0 + last * LSTEP}" stroke="#5b7ea8" stroke-width="3"/>`);
});
TOPICS.forEach((tp, r) => {
  const y = LANE0 + r * LSTEP;
  S.forEach((s, i) => {
    const cx = colX(i);
    if (tp.pub.includes(s.id)) pubMark(cx, y);
    else if (tp.sub[s.id]) {
      subMark(cx, y);
      tp.sub[s.id].forEach((ln, k) => {
        const tw = ln.length * 8.8 + 14, ty = y + 40 + k * 21;
        add(`<rect x="${cx - tw / 2}" y="${ty - 16}" width="${tw}" height="21" rx="5" fill="${C.bg}"/>`);
        add(text(cx, ty, ln, { size: 17, fill: "#c9d5e3" }));
      });
    }
  });
});

// ---------------------------------------------------------------- chains (workflows and data flow)
const NH = 90;
const nodeW = (n) => Math.max(n.name.length * 12.6, (n.sub || "").length * 9.9) + 92;
function node(x, y, n) {
  const w = nodeW(n);
  card(x, y, w, NH);
  icon(n.icon, x + 40, y + NH / 2, 22);
  add(text(x + 74, y + (n.sub ? 39 : 52), n.name, { size: 22, weight: 700, anchor: "start" }));
  if (n.sub) add(text(x + 74, y + 68, n.sub, { size: 18, fill: C.muted, anchor: "start" }));
  return w;
}
// Nodes spread over the width; each hop is HTTP (solid), a topic (dashed) or a step inside one service (dotted),
// labelled above the arrow. A group draws a dashed frame round the nodes that run inside one service.
const DASH = { http: "", event: "10 7", local: "3 6" };
function chain(x, y, w, nodes, hops, groups = []) {
  const ws = nodes.map(nodeW), gap = (w - ws.reduce((a, b) => a + b)) / (nodes.length - 1);
  const xs = []; { let c = x; ws.forEach((nw) => { xs.push(c); c += nw + gap; }); }
  for (const g of groups) {
    const gx = xs[g.from] - 14, gw = xs[g.to] + ws[g.to] + 14 - gx, gy = y - 4, gh = NH + 16;
    add(`<rect x="${gx}" y="${gy}" width="${gw}" height="${gh}" rx="16" fill="#132640" stroke="#6f9ed6" stroke-width="2" stroke-dasharray="7 6"/>`);
    const tw = g.label.length * 9.6 + 26;
    const ly = gy + gh;
    add(`<rect x="${gx + gw / 2 - tw / 2}" y="${ly - 13}" width="${tw}" height="26" rx="6" fill="${C.bg}"/>`);
    add(text(gx + gw / 2, ly + 6, g.label, { size: 17.5, weight: 700, fill: "#9fcdf0" }));
  }
  let cx = x;
  nodes.forEach((n, i) => {
    node(cx, y, n);
    if (i < hops.length) {
      const a = cx + ws[i], b = a + gap, mid = (a + b) / 2, h = hops[i];
      const event = h.kind === "event";
      add(line([[a + 4, y + NH / 2], [b - 6, y + NH / 2]], { dash: DASH[h.kind] }));
      if (h.label) {
        // A label is one line, or an array of lines stacked upwards (a long topic name split after its prefix).
        const lines = Array.isArray(h.label) ? h.label : [h.label];
        add(`<path d="M${mid} ${y - 8}V${y + NH / 2 - 6}" stroke="${C.dim}" stroke-width="1.5" stroke-dasharray="2 3"/>`);
        lines.forEach((ln, k) => add(text(mid, y - 14 - (lines.length - 1 - k) * 22, ln, { size: 18, weight: 600, fill: event ? "#9fcdf0" : C.muted })));
      }
    }
    cx += ws[i] + gap;
  });
}
const http = (label = "HTTP") => ({ kind: "http", label });
const ev = (label) => ({ kind: "event", label });
const local = (label) => ({ kind: "local", label });
const N = (icon, name, sub) => ({ icon, name, sub });

function section(y, title, rows) {
  const pad = 30, rowH = NH + 120, noteH = 34;
  const GX = 22; // extra room under a row whose service frame carries its label on the bottom edge
  const hs = rows.map((r) => rowH + (r.note ? noteH : 0) + (r.groups ? GX : 0));
  const h = 70 + hs.reduce((a, b) => a + b) + (rows.length - 1) * 26 + 20;
  cluster(L, y, FW, h, title, 28);
  let yy = y + 64;
  rows.forEach((r, i) => {
    cluster(L + pad, yy, FW - 2 * pad, hs[i], r.title, 21);
    chain(L + pad + 26, yy + 74, FW - 2 * pad - 52, r.nodes, r.hops, r.groups);
    if (r.note) add(text(L + pad + 28, yy + 74 + NH + 40 + (r.groups ? GX : 0), r.note, { size: 18.5, fill: C.muted, anchor: "start" }));
    yy += hs[i] + 26;
  });
  return y + h;
}

// ---------------------------------------------------------------- 2. workflows (the six core cases)
let y = AY + AH + 70;
y = section(y, "Workflows · the six core cases", [
  {
    title: "Onboarding · cases 1 and 2 (choreography)",
    nodes: [N("user", "Customer", "registers"), N("route", "Gateway", "/kyc"), N("dotnet", "KYC", "Pending"), N("dotnet", "Screening", "name check"), N("dotnet", "KYC", "decides"), N("dotnet", "Wallet", "opens a wallet"), N("dotnet", "Notification", "welcome email")],
    hops: [http(), http(), ev("kyc.customers"), ev("screening.results"), ev("kyc.customers"), ev("wallet.events")],
    note: "Flagged name (case 2): KYC rejects; Notification emails the rejection. Realtime pushes each status change to the owner (WebSocket through the gateway).",
  },
  {
    title: "Top-up · case 3 (request and result over Kafka)",
    nodes: [N("user", "Customer", "tops up"), N("route", "Gateway", "/wallet"), N("dotnet", "Wallet", "202 Pending"), N("card", "Partners", "card gateway"), N("dotnet", "Wallet", "credits, ledger"), N("dotnet", "Notification", "top-up email")],
    hops: [http("HTTP · Idempotency-Key"), http(), ev("partners.card-charge-requests"), ev("partners.card-charge-results"), ev("wallet.events")],
    note: "The card gateway is a fake in the Partners service, keyed by the top-up id. A decline: wallet.top-up-declined.v1. Accounting and Realtime follow wallet.events.",
  },
  {
    title: "P2P transfer · cases 4 and 5 (orchestrated saga)",
    nodes: [N("user", "Customer", "sends money"), N("route", "Gateway", "/wallet"), N("dotnet", "Wallet", "holds the funds"), N("dotnet", "Screening", "limit and flags"), N("dotnet", "Wallet", "posts both wallets"), N("dotnet", "Notification", "transfer emails")],
    hops: [http(), http(), ev("screening.requests"), ev("screening.results"), ev("wallet.events")],
    note: "Flagged (case 5), or no result within Sagas:TransferTimeout (10 min): the hold is released, the transfer rejected. Accounting follows both topics.",
  },
  {
    title: "Withdrawal · case 6 (saga with an unreliable partner)",
    nodes: [N("user", "Customer", "withdraws"), N("route", "Gateway", "/wallet"), N("dotnet", "Wallet", "holds the funds"), N("dotnet", "Payout", "claims, retries"), N("bank", "Partners", "fake bank"), N("dotnet", "Payout", "records it"), N("dotnet", "Wallet", "settles the hold")],
    hops: [http(), http(), ev("payout.requests"), ev(["partners.", "bank-payment-requests"]), ev(["partners.", "bank-payment-results"]), ev("payout.results")],
    note: "Every attempt asks with the same key (payout id); no answer by BankTimeout is unknown, asked again, never failed. Wallet then emits wallet.events.",
  },
]);

// ---------------------------------------------------------------- 3. data flow inside the services
y = section(y + 70, "Data flow inside the services", [
  {
    title: "KYC write path · event sourcing, then CQRS projections",
    nodes: [N("api", "KYC API", "command"), N("esdb", "EventStoreDB", "customer-{id}"), N("worker", "Publisher", "outbox, one tx"), N("kafka", "Kafka", "kyc.customers"), N("worker", "KYC Worker", "projections"), N("mongo", "Read models", "Mongo · ES · CH")],
    hops: [local("append"), local("$all"), ev("relay"), ev("inbox"), local("upsert")],
  },
  {
    title: "KYC read path · cache-aside, never the write store",
    nodes: [N("user", "Client", "GET customer"), N("route", "Gateway", "/kyc"), N("api", "KYC API", "query"), N("redis", "Cache", "DistCache or Redis"), N("mongo", "MongoDB", "on a cache miss")],
    hops: [http(), http(), local("lookup"), local("miss")],
  },
  {
    title: "Screening search index · change data capture",
    nodes: [N("pg", "PostgreSQL", "sanctions, checks"), N("cdc", "Debezium", "reads the WAL"), N("kafka", "Kafka", "screening.cdc.*"), N("worker", "Screening Worker", "indexer"), N("es", "Elasticsearch", "LSN as version")],
    hops: [local("WAL"), ev("CDC"), ev("consume"), local("index")],
  },
]);

const H = y + 50;
const svg = `<svg xmlns="http://www.w3.org/2000/svg" viewBox="0 0 ${W} ${H}" width="${W}" height="${H}" role="img" aria-label="Digital Wallet: how work and data flow">
<title>Digital Wallet: how work and data flow</title>
<defs>
<marker id="chev" viewBox="0 0 14 14" refX="12" refY="7" markerWidth="16" markerHeight="16" orient="auto-start-reverse" markerUnits="userSpaceOnUse"><path d="M2 1.5 L12 7 L2 12.5" fill="none" stroke="${C.line}" stroke-width="2.2"/></marker>
</defs>
<rect width="${W}" height="${H}" fill="${C.bg}"/>
${P.join("\n")}
</svg>
`;
fs.writeFileSync(out, svg);
console.log("wrote", out, W + "x" + H);
