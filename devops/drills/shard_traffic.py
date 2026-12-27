"""Traffic, probes and checks of the drill "one Wallet shard's primary down" (shard-primary-down.sh runs it).

Runs in a container on the stack's network (standard library only). Three phases:

  setup    registers customers in KYC until each physical shard holds WALLETS_PER_SHARD wallets (the shard is read
           from the wallet id: a UUIDv8 carries its virtual shard), and funds every wallet with a top-up;
  traffic  until the file <out>/stop appears: per shard, top-ups, transfers inside the shard and wallet reads straight
           to wallet-api's replicas (the gateway's money bucket would answer 429 to a drill); transfers both ways
           between the shards; every second each wallet-api replica's /health/ready and /health/shards, the gateway's
           /wallet/health/ready and one wallet read per shard through the gateway; every 5 s Prometheus' alerts; every
           3 s the accepted top-ups and transfers not final yet (how long each took to become final);
  settle   waits until every accepted top-up and transfer has a final state, then compares each wallet's balance with
           what the accepted operations say it must be, and writes <out>/report.json and <out>/report.txt (the phases
           come from <out>/marks, written by the shell script around the stop and the start).

Environment: OUT (default /out), WALLET_API (comma separated base URLs of the wallet-api replicas), KYC_API, GATEWAY,
PROMETHEUS, WALLETS_PER_SHARD (2), TOPUP_EVERY (1.0 s per shard), TRANSFER_EVERY (2.0 s per shard), CROSS_EVERY
(3.0 s per direction), READ_EVERY (1.0 s per shard), SETTLE_TIMEOUT (480 s), MAX_TRAFFIC (1800 s).
"""

import itertools
import json
import os
import threading
import time
import urllib.error
import urllib.request
import uuid
from collections import Counter, defaultdict

OUT = os.environ.get("OUT", "/out")
WALLET_APIS = [u.rstrip("/") for u in os.environ.get("WALLET_API", "http://wallet-api:8080").split(",") if u]
KYC_API = os.environ.get("KYC_API", "http://api:8080").rstrip("/")
GATEWAY = os.environ.get("GATEWAY", "http://gateway:8080").rstrip("/")
PROMETHEUS = os.environ.get("PROMETHEUS", "http://prometheus:9090").rstrip("/")
PER_SHARD = int(os.environ.get("WALLETS_PER_SHARD", "2"))
TOPUP_EVERY = float(os.environ.get("TOPUP_EVERY", "1.0"))
TRANSFER_EVERY = float(os.environ.get("TRANSFER_EVERY", "2.0"))
CROSS_EVERY = float(os.environ.get("CROSS_EVERY", "3.0"))
READ_EVERY = float(os.environ.get("READ_EVERY", "1.0"))
SETTLE_TIMEOUT = float(os.environ.get("SETTLE_TIMEOUT", "480"))
MAX_TRAFFIC = float(os.environ.get("MAX_TRAFFIC", "1800"))
# Longer than PgBouncer's query_wait_timeout (30 s): a request waiting for a stopped server gets its real answer.
TIMEOUT = 35.0

FUNDING = 5_000_000  # minor units per wallet before the traffic
TOPUP_AMOUNT = 1_000
TRANSFER_AMOUNT = 100
SHARDS = ("wallet", "wallet_02")  # the overlay's map: virtual shards 0-31, 32-63

_rr = itertools.count()
_lock = threading.Lock()
requests_log = []  # (t, category, shard, status, seconds)
probes = []  # (t, probe, status, detail)
alerts_seen = {}  # key -> {"alertname", "labels", "first_pending", "first_firing", "last_seen", "activeAt"}
accepted_topups = []  # (wallet_id, topup_id, amount)
accepted_transfers = []  # (from_wallet, to_wallet, transfer_id, amount)
accepted_at = {}  # top-up or transfer id -> (time accepted, kind, shard)
final_at = {}  # top-up or transfer id -> time first seen final
stop = threading.Event()


def log(msg):
    print(f"{time.strftime('%H:%M:%S')} {msg}", flush=True)


def call(method, url, body=None, key=None, timeout=TIMEOUT):
    """Returns (status, parsed body or text); status is an int, or 'timeout' / 'conn' for no answer."""
    data = json.dumps(body).encode() if body is not None else None
    req = urllib.request.Request(url, data=data, method=method)
    if data is not None:
        req.add_header("Content-Type", "application/json")
    if key:
        req.add_header("Idempotency-Key", key)
    try:
        with urllib.request.urlopen(req, timeout=timeout) as resp:
            raw = resp.read()
            return resp.status, _parse(raw)
    except urllib.error.HTTPError as e:
        return e.code, _parse(e.read())
    except TimeoutError:
        return "timeout", None
    except (urllib.error.URLError, ConnectionError, OSError) as e:
        return ("timeout" if "timed out" in str(e) else "conn"), None


def _parse(raw):
    try:
        return json.loads(raw) if raw else None
    except ValueError:
        return raw[:200].decode(errors="replace")


def wallet_api():
    return WALLET_APIS[next(_rr) % len(WALLET_APIS)]


def shard_of_wallet(wallet_id):
    b = uuid.UUID(wallet_id).bytes
    if b[6] >> 4 != 8:
        return "wallet"  # an id from before sharding lives on the legacy shard
    vshard = ((b[6] & 0x0F) << 2) | (b[7] >> 6)
    return "wallet" if vshard < 32 else "wallet_02"


def record(category, shard, status, seconds):
    with _lock:
        requests_log.append((time.time(), category, shard, status, round(seconds, 3)))


# ---------------------------------------------------------------- setup


def setup():
    run = uuid.uuid4().hex[:6]
    wallets = {s: [] for s in SHARDS}
    for attempt in range(40):
        if all(len(wallets[s]) >= PER_SHARD for s in SHARDS):
            break
        batch = []
        for i in range(4):
            status, body = call("POST", f"{KYC_API}/api/customers", {
                "firstName": "Drill", "lastName": f"Shard{run}x{attempt}x{i}", "dob": "1990-05-17",
                "customerAddress": {"street": "1 Road", "city": "Dhaka", "country": "Bangladesh", "zipCode": "1207"}})
            if status != 201:
                raise SystemExit(f"register: {status} {body}")
            batch.append(body["id"])
        for customer in batch:
            wallet = wait_wallet(customer)
            if wallet and len(wallets[shard_of_wallet(wallet)]) < PER_SHARD:
                wallets[shard_of_wallet(wallet)].append(wallet)
    if not all(len(wallets[s]) >= PER_SHARD for s in SHARDS):
        raise SystemExit(f"setup: not enough wallets per shard: {wallets}")
    log(f"wallets: {json.dumps(wallets)}")
    for w in wallets["wallet"] + wallets["wallet_02"]:
        for _ in range(3):  # the fake card gateway may decline a share of charges (Partners:CardGateway:DeclineRate)
            status, body = call("POST", f"{wallet_api()}/api/wallets/{w}/top-ups", {"amount": FUNDING}, key=str(uuid.uuid4()))
            if status != 202:
                raise SystemExit(f"funding top-up {w}: {status} {body}")
            accepted_topups.append((w, body["topUpId"], FUNDING))
            final = wait_final(f"/api/top-ups/{body['topUpId']}", ("Pending",), 180)
            if final and final.get("status") == "Completed":
                break
        else:
            raise SystemExit(f"funding of {w} failed three times")
    return wallets


def wait_wallet(customer, patience=180):
    deadline = time.time() + patience
    while time.time() < deadline:
        status, body = call("GET", f"{KYC_API}/api/customers/{customer}")
        if status == 200 and body and body.get("status") not in (None, "Pending"):
            if body["status"] != "Verified":
                return None
            status, body = call("GET", f"{wallet_api()}/api/wallets?customerId={customer}")
            if status == 200:
                return body["walletId"]
        time.sleep(1)
    raise SystemExit(f"customer {customer}: no wallet after {patience} s")


def wait_final(path, open_states, patience):
    deadline = time.time() + patience
    while time.time() < deadline:
        status, body = call("GET", f"{wallet_api()}{path}")
        if status == 200 and body.get("status") not in open_states:
            return body
        time.sleep(1)
    return None


# ---------------------------------------------------------------- traffic


def every(period, fn):
    def loop():
        next_at = time.time()
        while not stop.is_set():
            fn()
            next_at = max(next_at + period, time.time())  # no catch-up burst after a slow call
            stop.wait(max(0.0, next_at - time.time()))
    t = threading.Thread(target=loop, daemon=True)
    t.start()
    return t


def topup_loop(shard, wallets):
    cycle = itertools.cycle(wallets)

    def step():
        w = next(cycle)
        started = time.time()
        status, body = call("POST", f"{wallet_api()}/api/wallets/{w}/top-ups", {"amount": TOPUP_AMOUNT}, key=str(uuid.uuid4()))
        record("top-up", shard, status, time.time() - started)
        if status == 202:
            with _lock:
                accepted_topups.append((w, body["topUpId"], TOPUP_AMOUNT))
                accepted_at[body["topUpId"]] = (started, "top-up", shard)
    return step


def transfer_loop(category, shard, pairs):
    cycle = itertools.cycle(pairs)

    def step():
        src, dst = next(cycle)
        started = time.time()
        status, body = call("POST", f"{wallet_api()}/api/transfers",
                            {"fromWalletId": src, "toWalletId": dst, "amount": TRANSFER_AMOUNT}, key=str(uuid.uuid4()))
        record(category, shard, status, time.time() - started)
        if status == 202:
            with _lock:
                accepted_transfers.append((src, dst, body["transferId"], TRANSFER_AMOUNT))
                accepted_at[body["transferId"]] = (started, category, shard)
    return step


def read_loop(shard, wallets):
    cycle = itertools.cycle(wallets)

    def step():
        started = time.time()
        status, _ = call("GET", f"{wallet_api()}/api/wallets/{next(cycle)}")
        record("read", shard, status, time.time() - started)
    return step


def probe_loop():
    def step():
        now = time.time()
        for base in WALLET_APIS:
            status, body = call("GET", f"{base}/health/ready", timeout=5)
            detail = body if isinstance(body, str) else json.dumps(body)[:300] if body else ""
            probes.append((now, f"ready {base.split('//')[1]}", status, detail))
            status, body = call("GET", f"{base}/health/shards", timeout=5)
            detail = body if isinstance(body, str) else json.dumps(body)[:300] if body else ""
            probes.append((now, f"shards {base.split('//')[1]}", status, detail))
        status, _ = call("GET", f"{GATEWAY}/wallet/health/ready", timeout=5)
        probes.append((now, "ready gateway", status, ""))
    return step


def gateway_read_loop(shard, wallet):
    def step():
        started = time.time()
        status, _ = call("GET", f"{GATEWAY}/wallet/api/wallets/{wallet}")
        record("gateway read", shard, status, time.time() - started)
    return step


def completion_step():
    """Notes when each accepted top-up or transfer is first seen final (at most 150 of the oldest open ones a round)."""
    with _lock:
        open_ids = sorted((v[0], k, v[1]) for k, v in accepted_at.items() if k not in final_at)[:150]
    for _, oid, kind in open_ids:
        path = f"/api/top-ups/{oid}" if kind == "top-up" else f"/api/transfers/{oid}"
        status, body = call("GET", f"{wallet_api()}{path}", timeout=10)
        if status == 200 and body.get("status") not in ("Pending", "Screening", "Settling"):
            with _lock:
                final_at[oid] = time.time()


def alerts_step():
    status, body = call("GET", f"{PROMETHEUS}/api/v1/alerts", timeout=5)
    if status != 200:
        return
    now = time.time()
    for a in body["data"]["alerts"]:
        labels = a["labels"]
        key = labels["alertname"] + "|" + ",".join(f"{k}={v}" for k, v in sorted(labels.items()) if k != "alertname")
        seen = alerts_seen.setdefault(key, {"alertname": labels["alertname"], "labels": labels, "first_pending": None,
                                            "first_firing": None, "last_seen": None, "activeAt": a.get("activeAt")})
        if a["state"] == "pending" and seen["first_pending"] is None:
            seen["first_pending"] = now
        if a["state"] == "firing" and seen["first_firing"] is None:
            seen["first_firing"] = now
        seen["last_seen"] = now


def traffic(wallets):
    s1, s2 = wallets["wallet"], wallets["wallet_02"]
    threads = []
    for shard, ws in wallets.items():
        threads.append(every(TOPUP_EVERY, topup_loop(shard, ws)))
        threads.append(every(TRANSFER_EVERY, transfer_loop("transfer", shard, [(ws[0], ws[1]), (ws[1], ws[0])])))
        threads.append(every(READ_EVERY, read_loop(shard, ws)))
    threads.append(every(CROSS_EVERY, transfer_loop("cross 1->2", "wallet", [(s1[0], s2[0]), (s1[1], s2[1])])))
    threads.append(every(CROSS_EVERY, transfer_loop("cross 2->1", "wallet_02", [(s2[0], s1[0]), (s2[1], s1[1])])))
    threads.append(every(1.0, probe_loop()))
    for shard, ws in wallets.items():
        threads.append(every(1.0, gateway_read_loop(shard, ws[0])))
    threads.append(every(5.0, alerts_step))
    threads.append(every(3.0, completion_step))
    started = time.time()
    while not os.path.exists(os.path.join(OUT, "stop")) and time.time() - started < MAX_TRAFFIC:
        time.sleep(0.5)
    stop.set()
    for t in threads:
        t.join(timeout=TIMEOUT + 5)
    log(f"traffic stopped after {time.time() - started:.0f} s: {len(requests_log)} requests")


# ---------------------------------------------------------------- settle and report


def settle(wallets):
    pending_t = {t for _, t, _ in accepted_topups}
    pending_x = {x for _, _, x, _ in accepted_transfers}
    final_t, final_x = {}, {}
    deadline = time.time() + SETTLE_TIMEOUT
    alerts_next = 0.0
    while (pending_t or pending_x) and time.time() < deadline:
        for t in list(pending_t):
            status, body = call("GET", f"{wallet_api()}/api/top-ups/{t}")
            if status == 200 and body["status"] != "Pending":
                final_t[t] = body["status"]
                pending_t.discard(t)
        for x in list(pending_x):
            status, body = call("GET", f"{wallet_api()}/api/transfers/{x}")
            if status == 200 and body["status"] not in ("Screening", "Settling"):
                final_x[x] = (body["status"], body.get("rejectionReason"))
                pending_x.discard(x)
        if time.time() >= alerts_next:
            alerts_step()
            alerts_next = time.time() + 5
        if pending_t or pending_x:
            log(f"settle: {len(pending_t)} top-up(s), {len(pending_x)} transfer(s) not final yet")
            time.sleep(5)
    settled_at = time.time()
    expected = Counter()
    for w, t, amount in accepted_topups:
        if final_t.get(t) == "Completed":
            expected[w] += amount
    for src, dst, x, amount in accepted_transfers:
        if final_x.get(x, ("?",))[0] == "Completed":
            expected[src] -= amount
            expected[dst] += amount
    balances = {}
    for w in wallets["wallet"] + wallets["wallet_02"]:
        status, body = call("GET", f"{wallet_api()}/api/wallets/{w}")
        balances[w] = body["balance"] if status == 200 else None
    return {
        "settled_at": settled_at,
        "still_open": {"top-ups": sorted(pending_t), "transfers": sorted(pending_x)},
        "top-up outcomes": dict(Counter(final_t.values())),
        "transfer outcomes": {f"{k[0]}{'/' + k[1] if k[1] else ''}": v for k, v in Counter(final_x.values()).items()},
        "transfer outcomes by kind": transfer_outcomes_by_kind(final_x, wallets),
        "wallets": {w: {"shard": shard_of_wallet(w), "balance": balances[w], "expected": expected[w],
                        "ok": balances[w] == expected[w]} for w in balances},
    }


def transfer_outcomes_by_kind(final_x, wallets):
    out = defaultdict(Counter)
    for src, dst, x, _ in accepted_transfers:
        a, b = shard_of_wallet(src), shard_of_wallet(dst)
        kind = "inside " + a if a == b else f"{a} -> {b}"
        out[kind][final_x.get(x, ("open",))[0]] += 1
    return {k: dict(v) for k, v in out.items()}


def read_marks():
    marks = {}
    path = os.path.join(OUT, "marks")
    if os.path.exists(path):
        for line in open(path):
            name, value = line.split()
            marks[name] = float(value)
    return marks


def phase(t, marks):
    if "stop" not in marks or t < marks["stop"]:
        return "1 before"
    if "start" not in marks or t < marks["start"]:
        return "2 down"
    return "3 after"


def report(wallets, settled):
    marks = read_marks()
    t0 = marks.get("stop", requests_log[0][0] if requests_log else time.time())
    rel = lambda t: None if t is None else round(t - t0, 1)  # noqa: E731
    table = defaultdict(Counter)
    for t, category, shard, status, _ in requests_log:
        table[(category, shard, phase(t, marks))][str(status)] += 1
    # Shard 2 back: the first accepted write on it after the start, and the first moment from which every
    # wallet-api replica stayed ready.
    started = marks.get("start")
    first_ok = {}
    if started:
        for t, category, shard, status, _ in sorted(requests_log):
            if t >= started and status in (200, 202) and (category, shard) not in first_ok:
                first_ok[(category, shard)] = round(t - started, 1)
    ready = defaultdict(list)
    for t, probe, status, _ in probes:
        ready[probe].append((t, status))
    readiness = {}
    for probe, samples in ready.items():
        down = [t for t, s in samples if s != 200]
        readiness[probe] = {
            "not ready from": rel(min(down)) if down else None,
            "not ready until": rel(max(down)) if down else None,
            "not-ready samples": len(down), "samples": len(samples),
            "codes": dict(Counter(str(s) for _, s in samples)),
        }
    detail = next((d for _, p, s, d in probes if p.startswith("ready ") and s != 200 and d), "")
    shards_detail = next((d for _, p, s, d in probes if p.startswith("shards ") and s != 200 and d), "")
    alerts = sorted(({"alert": v["alertname"], "labels": {k: x for k, x in v["labels"].items()
                                                           if k in ("node", "job", "shard", "topic", "consumergroup", "severity")},
                      "pending at": rel(v["first_pending"]), "firing at": rel(v["first_firing"]),
                      "last seen": rel(v["last_seen"])} for v in alerts_seen.values()),
                    key=lambda a: (a["pending at"] if a["pending at"] is not None else a["firing at"] or 0))
    result = {
        "marks (s from the stop)": {k: rel(v) for k, v in marks.items()},
        "wallets": wallets,
        "requests": {f"{c} | {s} | {p}": dict(v) for (c, s, p), v in sorted(table.items())},
        "first success after the start (s)": {f"{c} | {s}": v for (c, s), v in sorted(first_ok.items())},
        "readiness (s from the stop)": readiness,
        "a not-ready answer": detail,
        "a /health/shards answer while a shard was down": shards_detail,
        "time to final, by when accepted (s: count, p50, p95, max; open = not final when the traffic stopped)": time_to_final(marks),
        "alerts (s from the stop)": alerts,
        "settle": dict(settled, settled_at=rel(settled["settled_at"])),
        "latency p50/p95/max per category and phase (s)": latencies(marks),
    }
    with open(os.path.join(OUT, "report.json"), "w") as f:
        json.dump(result, f, indent=2)
    with open(os.path.join(OUT, "report.txt"), "w") as f:
        f.write(text_report(result))
    print(text_report(result), flush=True)


def time_to_final(marks):
    groups = defaultdict(list)
    for oid, (t, kind, shard) in accepted_at.items():
        groups[f"{kind} | {shard} | {phase(t, marks)}"].append(final_at[oid] - t if oid in final_at else None)
    out = {}
    for k, v in sorted(groups.items()):
        done = sorted(x for x in v if x is not None)
        out[k] = {"count": len(v), "open": len(v) - len(done)}
        if done:
            out[k].update(p50=round(done[len(done) // 2], 1), p95=round(done[min(len(done) - 1, int(len(done) * 0.95))], 1),
                          max=round(done[-1], 1))
    return out


def latencies(marks):
    groups = defaultdict(list)
    for t, category, shard, _, seconds in requests_log:
        groups[f"{category} | {shard} | {phase(t, marks)}"].append(seconds)
    out = {}
    for k, v in sorted(groups.items()):
        v.sort()
        out[k] = [v[len(v) // 2], v[min(len(v) - 1, int(len(v) * 0.95))], v[-1]]
    return out


def text_report(r):
    lines = ["== marks (s from the stop)", f"  {r['marks (s from the stop)']}", "== requests (category | shard | phase): status counts"]
    lines += [f"  {k}: {v}" for k, v in r["requests"].items()]
    lines.append("== first success after the start (s)")
    lines += [f"  {k}: {v}" for k, v in r["first success after the start (s)"].items()]
    lines.append("== readiness (s from the stop)")
    lines += [f"  {k}: {v}" for k, v in r["readiness (s from the stop)"].items()]
    lines.append(f"  a not-ready answer: {r['a not-ready answer']}")
    lines.append(f"  a /health/shards answer while a shard was down: {r['a /health/shards answer while a shard was down']}")
    key = next(k for k in r if k.startswith("time to final"))
    lines.append(f"== {key}")
    lines += [f"  {k}: {v}" for k, v in r[key].items()]
    lines.append("== alerts seen (s from the stop)")
    lines += [f"  {a}" for a in r["alerts (s from the stop)"]] or ["  none"]
    s = r["settle"]
    lines.append("== settle")
    lines.append(f"  settled at {s['settled_at']} s; still open: {s['still_open']}")
    lines.append(f"  top-ups: {s['top-up outcomes']}; transfers: {s['transfer outcomes']}")
    lines.append(f"  transfers by kind: {s['transfer outcomes by kind']}")
    bad = {w: v for w, v in s["wallets"].items() if not v["ok"]}
    lines.append(f"  balances equal to the accepted operations: {len(s['wallets']) - len(bad)} of {len(s['wallets'])}")
    lines += [f"  MISMATCH {w}: {v}" for w, v in bad.items()]
    lines.append("== latency p50/p95/max (s)")
    lines += [f"  {k}: {v}" for k, v in r["latency p50/p95/max per category and phase (s)"].items()]
    return "\n".join(lines) + "\n"


def main():
    log(f"wallet-api: {WALLET_APIS}; kyc: {KYC_API}; gateway: {GATEWAY}; prometheus: {PROMETHEUS}")
    wallets = setup()
    with open(os.path.join(OUT, "wallets.json"), "w") as f:
        json.dump(wallets, f)
    open(os.path.join(OUT, "ready"), "w").close()  # the shell script waits for this before its warm-up
    traffic(wallets)
    settled = settle(wallets)
    report(wallets, settled)


if __name__ == "__main__":
    main()
