#!/usr/bin/env python3
"""Continuous Wallet traffic for the resharding drill (drill.sh; docs/design/11-postgres-sharding-plan.md, section 7).

Registers customers through KYC (the gateway's /kyc), waits for their wallets, funds them, then keeps top-ups,
transfers, withdrawals and reads going from several threads until the stop file appears. Every money-moving POST
carries an Idempotency-Key; on 503 (a virtual shard frozen for a move) or 429 it waits Retry-After, and on 409 (a
concurrent change of the same wallet) a moment, then sends the same request with the same key again, as a client
should. Keep the rate within what Screening and the card gateway absorb (the defaults: about 4 operations a second),
or the outcomes lag and the storyline's waits time out. At the end it waits until every accepted operation has an
outcome and checks every wallet's balance against what the accepted operations add up to: money lost or made twice
shows up as a mismatch.

Standard library only. Writes requests.jsonl (one line per HTTP attempt) and summary.json to the output folder.

  load.py --gateway http://localhost:18090 --out DIR --stop-file FILE [--customers 32] [--workers 2] [--pause 0.4]
"""
import argparse
import json
import os
import random
import string
import sys
import threading
import time
import urllib.error
import urllib.request
import uuid

MOVING_DEFAULT = "32-63"


def ranges(text):
    out = set()
    for part in filter(None, (p.strip() for p in text.split(","))):
        lo, _, hi = part.partition("-")
        out.update(range(int(lo), int(hi or lo) + 1))
    return out


def vshard_in_id(value):
    """The virtual shard a UUIDv8 id of Wallet's carries (6 bits after the version); None for other ids."""
    b = uuid.UUID(value).bytes
    if b[6] >> 4 == 8 and b[8] & 0xC0 == 0x80:
        return ((b[6] & 0x0F) << 2) | (b[7] >> 6)
    return None


class Client:
    def __init__(self, gateway, log):
        self.gateway = gateway.rstrip("/")
        self.log = log
        self.lock = threading.Lock()

    def call(self, method, path, body=None, key=None, op="read", wallet=None, patience=180.0):
        """One request; 503/429 are retried with the same key after Retry-After, up to `patience` seconds."""
        started = time.time()
        attempt = 0
        while True:
            attempt += 1
            data = json.dumps(body).encode() if body is not None else None
            request = urllib.request.Request(self.gateway + path, data=data, method=method)
            request.add_header("Content-Type", "application/json")
            if key:
                request.add_header("Idempotency-Key", key)
            t0 = time.time()
            status, payload, retry_after = 0, None, None
            try:
                with urllib.request.urlopen(request, timeout=30) as response:
                    status = response.status
                    raw = response.read()
                    payload = json.loads(raw) if raw else None
            except urllib.error.HTTPError as error:
                status = error.code
                retry_after = error.headers.get("Retry-After")
                try:
                    payload = json.loads(error.read() or b"null")
                except ValueError:
                    payload = None
            except Exception as error:  # noqa: BLE001 - a transport error is a result too
                status, payload = -1, {"error": str(error)}
            ms = (time.time() - t0) * 1000
            with self.lock:
                self.log.write(json.dumps({
                    "t": round(t0, 3), "op": op, "method": method, "path": path.split("?")[0], "wallet": wallet,
                    "vshard": vshard_in_id(wallet) if wallet else None, "status": status, "ms": round(ms, 1),
                    "attempt": attempt, "retry_after": retry_after}) + "\n")
            if status in (503, 429) and time.time() - started < patience:
                time.sleep(float(retry_after) if retry_after and retry_after.isdigit() else 1.0)
                continue
            if status == 409 and key and time.time() - started < patience:
                time.sleep(0.2)  # a concurrent change of the same wallet won: nothing was saved, send it again
                continue
            return status, payload


def main():
    parser = argparse.ArgumentParser()
    parser.add_argument("--gateway", default="http://localhost:18090")
    parser.add_argument("--out", required=True)
    parser.add_argument("--stop-file", required=True)
    parser.add_argument("--customers", type=int, default=32)
    parser.add_argument("--workers", type=int, default=2)
    parser.add_argument("--pause", type=float, default=0.4, help="seconds between a worker's operations")
    parser.add_argument("--moving", default=MOVING_DEFAULT, help="the virtual shards being moved (for the report)")
    args = parser.parse_args()
    os.makedirs(args.out, exist_ok=True)
    moving = ranges(args.moving)
    log = open(os.path.join(args.out, "requests.jsonl"), "w", buffering=1)
    api = Client(args.gateway, log)
    run = "".join(random.choices(string.ascii_lowercase, k=6))

    def say(text):
        print(time.strftime("%H:%M:%S"), text, flush=True)

    # ---- customers and wallets ----
    customers = []
    for i in range(args.customers):
        status, body = api.call("POST", "/kyc/api/customers", {
            "firstName": "Drill", "lastName": f"Load{run}{i:03d}", "dob": "1990-05-17",
            "customerAddress": {"street": "1 Road", "city": "Dhaka", "country": "Bangladesh", "zipCode": "1207"},
        }, op="register")
        if status != 201:
            say(f"register failed: {status} {body}")
            return 2
        customers.append(body["id"])
    say(f"{len(customers)} customers registered; waiting for their wallets")
    wallets = {}
    deadline = time.time() + 300
    while len(wallets) < len(customers) and time.time() < deadline:
        for customer in customers:
            if customer not in wallets:
                status, body = api.call("GET", f"/wallet/api/wallets?customerId={customer}", op="wait-wallet")
                if status == 200 and body:
                    wallets[customer] = body["walletId"]
        time.sleep(1)
    if len(wallets) < len(customers):
        say(f"only {len(wallets)} of {len(customers)} wallets opened in 300 s")
        return 2
    ids = list(wallets.values())
    on_moving = sum(1 for w in ids if vshard_in_id(w) in moving)
    say(f"{len(ids)} wallets ({on_moving} on the moving virtual shards {args.moving})")

    ops = []  # every accepted money operation: kind, id, wallet(s), amount
    ops_lock = threading.Lock()

    def accept(kind, entry):
        with ops_lock:
            ops.append(dict(entry, kind=kind))

    def top_up(wallet, amount):
        status, body = api.call("POST", f"/wallet/api/wallets/{wallet}/top-ups", {"amount": amount}, key=str(uuid.uuid4()),
                                op="top-up", wallet=wallet)
        if status == 202:
            accept("top-up", {"id": body["topUpId"], "wallet": wallet, "amount": amount})
        return status

    for wallet in ids:
        top_up(wallet, 2_000_000)
    say("funding requested; waiting for the card gateway")
    deadline = time.time() + 180
    for op in list(ops):
        while time.time() < deadline:
            status, body = api.call("GET", f"/wallet/api/top-ups/{op['id']}", op="outcome", wallet=op["wallet"])
            if status == 200 and body.get("status") != "Pending":
                op["outcome"] = body["status"]
                break
            time.sleep(1)

    # ---- steady load ----
    open(os.path.join(args.out, "steady"), "w").close()
    say("steady load")
    stop = threading.Event()

    def worker(seed):
        rnd = random.Random(seed)
        while not stop.is_set() and not os.path.exists(args.stop_file):
            pick = rnd.random()
            wallet = rnd.choice(ids)
            if pick < 0.40:
                other = rnd.choice([w for w in ids if w != wallet])
                amount = rnd.randint(100, 5_000)
                status, body = api.call("POST", "/wallet/api/transfers",
                                        {"fromWalletId": wallet, "toWalletId": other, "amount": amount},
                                        key=str(uuid.uuid4()), op="transfer", wallet=wallet)
                if status == 202:
                    accept("transfer", {"id": body["transferId"], "wallet": wallet, "to": other, "amount": amount})
            elif pick < 0.60:
                top_up(wallet, rnd.randint(1_000, 5_000))
            elif pick < 0.70:
                amount = rnd.randint(100, 2_000)
                status, body = api.call("POST", "/wallet/api/withdrawals",
                                        {"walletId": wallet, "amount": amount, "bankAccountRef": f"OK-{run}"},
                                        key=str(uuid.uuid4()), op="withdrawal", wallet=wallet)
                if status == 202:
                    accept("withdrawal", {"id": body["withdrawalId"], "wallet": wallet, "amount": amount})
            else:
                api.call("GET", f"/wallet/api/wallets/{wallet}", op="read", wallet=wallet)
            time.sleep(args.pause)

    threads = [threading.Thread(target=worker, args=(i,), daemon=True) for i in range(args.workers)]
    for thread in threads:
        thread.start()
    while not os.path.exists(args.stop_file):
        time.sleep(0.5)
    stop.set()
    for thread in threads:
        thread.join(timeout=200)
    say(f"load stopped: {len(ops)} money operations accepted; waiting for their outcomes")

    # ---- outcomes ----
    terminal = {"top-up": ("Completed", "Declined"), "transfer": ("Completed", "Rejected"), "withdrawal": ("Completed", "Failed")}
    paths = {"top-up": "/wallet/api/top-ups/{}", "transfer": "/wallet/api/transfers/{}", "withdrawal": "/wallet/api/withdrawals/{}"}
    pending = [op for op in ops if "outcome" not in op]
    deadline = time.time() + 300
    while pending and time.time() < deadline:
        still = []
        for op in pending:
            status, body = api.call("GET", paths[op["kind"]].format(op["id"]), op="outcome", wallet=op["wallet"])
            if status == 200 and body.get("status") in terminal[op["kind"]]:
                op["outcome"] = body["status"]
            else:
                still.append(op)
        pending = still
        if pending:
            time.sleep(2)
    if pending:
        say(f"{len(pending)} operations without an outcome after 300 s")

    # ---- money: every wallet's balance against its accepted operations ----
    expected = {w: 0 for w in ids}
    for op in ops:
        if op.get("outcome") != "Completed":
            continue
        if op["kind"] == "top-up":
            expected[op["wallet"]] += op["amount"]
        elif op["kind"] == "withdrawal":
            expected[op["wallet"]] -= op["amount"]
        else:
            expected[op["wallet"]] -= op["amount"]
            expected[op["to"]] += op["amount"]
    actual, mismatches = {}, []
    for wallet in ids:
        status, body = api.call("GET", f"/wallet/api/wallets/{wallet}", op="final", wallet=wallet)
        actual[wallet] = body["balance"] if status == 200 else None
        if actual[wallet] != expected[wallet] or (status == 200 and body["availableBalance"] != body["balance"]):
            mismatches.append({"wallet": wallet, "expected": expected[wallet], "actual": actual[wallet],
                               "available": body.get("availableBalance") if status == 200 else None})

    # ---- the report ----
    log.close()
    rows = [json.loads(line) for line in open(os.path.join(args.out, "requests.jsonl"))]
    load_rows = [r for r in rows if r["op"] in ("top-up", "transfer", "withdrawal", "read")]
    by_status = {}
    for r in load_rows:
        by_status.setdefault(r["op"], {}).setdefault(str(r["status"]), 0)
        by_status[r["op"]][str(r["status"])] += 1
    unavailable = [r for r in rows if r["status"] == 503]
    off_moving = [r for r in unavailable if r["vshard"] is not None and r["vshard"] not in moving]
    other_errors = [r for r in rows if r["status"] not in (200, 201, 202, 503, 429, 409)
                    and not (r["op"] == "wait-wallet" and r["status"] == 404)]
    outcomes = {}
    for op in ops:
        outcomes.setdefault(op["kind"], {}).setdefault(op.get("outcome", "none"), 0)
        outcomes[op["kind"]][op.get("outcome", "none")] += 1
    summary = {
        "wallets": len(ids), "wallets_on_moving": on_moving, "moving": args.moving,
        "requests": len(rows), "load_requests_by_op_and_status": by_status,
        "load_started": min(r["t"] for r in load_rows) if load_rows else None,
        "load_ended": max(r["t"] for r in load_rows) if load_rows else None,
        "status_503": len(unavailable),
        "status_503_first": min((r["t"] for r in unavailable), default=None),
        "status_503_last": max((r["t"] for r in unavailable), default=None),
        "status_503_off_the_moving_vshards": len(off_moving),
        "status_503_wallets": len({r["wallet"] for r in unavailable}),
        "status_429": sum(1 for r in rows if r["status"] == 429),
        "status_409_retried": sum(1 for r in rows if r["status"] == 409),
        "other_errors": len(other_errors),
        "other_errors_sample": other_errors[:20],
        "operations": len(ops), "outcomes": outcomes, "without_outcome": len(pending),
        "money": {"expected_total": sum(expected.values()),
                  "actual_total": sum(v for v in actual.values() if v is not None),
                  "mismatched_wallets": len(mismatches), "mismatches": mismatches[:20]},
    }
    with open(os.path.join(args.out, "summary.json"), "w") as out:
        json.dump(summary, out, indent=2)
    say(json.dumps({k: summary[k] for k in ("requests", "status_503", "status_503_off_the_moving_vshards", "status_429", "status_409_retried",
                                              "other_errors", "operations", "without_outcome")}))
    say(json.dumps(summary["money"]))
    ok = not mismatches and not pending and not off_moving and not other_errors
    say("LOAD OK" if ok else "LOAD NOT OK")
    return 0 if ok else 1


if __name__ == "__main__":
    sys.exit(main())
