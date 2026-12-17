-- Daily aggregates, database {daily}: derived from the facts, never written by the application.
--
-- Each aggregate X has three parts:
--
--   daily_X_versions  a ReplacingMergeTree(version) keyed by day and dimensions. Every refresh APPENDS complete rows
--                     for the days it recomputed, stamped with the refresh's start time (version).
--   daily_X_mv        the RECENT refresh, every {refresh} seconds: rewrites only the last {window} days (+ today),
--                     reading only the facts of the last 2 x {window} days. Its work is bounded by recent data.
--   daily_X_full_mv   the FULL rebuild, every {rebuild} seconds and on every start: rewrites every day from all facts.
--   daily_X           a plain VIEW, what the API and Grafana read: for each day only the rows of that day's newest
--                     version (so a dimension that disappeared from a day, a transfer no longer pending, is gone).
--
-- The two refreshes run the SAME query (the {mv} statements are emitted twice by store.go), only the bounds differ:
--   {first_day}  the first day written (recent: today - {window}; full: 1970-01-01)
--   {read_from}  the oldest fact read (recent: today - 2 x {window}; full: everything)
--   {seed_day}   one empty "seed" row per day of the recent window, so a day that lost all its rows still gets a new
--                version; the view hides seed rows (count 0)
--
-- Business ids, not events, are counted (docs/idempotency.md, rule 2): each query groups the facts (read with FINAL)
-- per transfer, withdrawal, customer, screening or operation id first, then by day. A business id belongs to the day
-- of its ANCHOR fact: the request (transfers, payouts), the registration (KYC), its first fact (volumes, screenings).
-- An id whose anchor is not in the facts read is left out: so the recent refresh never moves an older id into the
-- window (its late outcome updates the old day at the next full rebuild), and an outcome whose request analytics
-- never saw is not counted (in either refresh, so the two always agree). The extra {window} days read before the
-- first written day keep an id that was re-sent (a new event id, a later time) anchored at its first copy.
--
-- Durations keep avg and quantile STATES, so the API merges any range of days exactly (avgMerge, quantilesMerge).
--
-- The refreshable views are dropped and recreated on every start of the consumer, so a changed query takes effect on
-- deploy, and the full rebuild runs at once. A changed versions table needs a new name. This database is disposable:
-- dropping it loses nothing that the next full rebuild does not recompute.

-- Volumes: one row per operation (wallet opened, top-up, transfer completed, withdrawal completed).

DROP VIEW IF EXISTS {daily}.daily_volumes{mv};

CREATE TABLE IF NOT EXISTS {daily}.daily_volumes_versions
(
    day        Date,
    version    DateTime64(3, 'UTC'),
    operation  LowCardinality(String),
    currency   LowCardinality(String),
    operations UInt64,
    amount     Int64
)
ENGINE = ReplacingMergeTree(version)
ORDER BY (day, operation, currency);

CREATE MATERIALIZED VIEW IF NOT EXISTS {daily}.daily_volumes{mv}
REFRESH EVERY {every} SECOND APPEND
TO {daily}.daily_volumes_versions
AS
SELECT
    day,
    now64(3, 'UTC')    AS version,
    operation,
    currency,
    countIf(NOT seed)  AS operations,
    sum(amt)           AS amount
FROM
(
    SELECT toDate(first_on) AS day, kind AS operation, cur AS currency, amt, false AS seed
    FROM
    (
        SELECT
            multiIf(operation = 'top-up', 'top-up', operation = 'transfer-completed', 'transfer',
                    operation = 'withdrawal-completed', 'withdrawal', 'wallet-opened') AS kind,
            operation_id,
            any(currency)    AS cur,
            any(amount)      AS amt,
            min(occurred_on) AS first_on
        FROM {facts}.wallet_operations FINAL
        WHERE operation IN ('wallet-opened', 'top-up', 'transfer-completed', 'withdrawal-completed')
          AND occurred_on >= {read_from}
        GROUP BY kind, operation_id
    )
    WHERE toDate(first_on) >= {first_day}
    UNION ALL
    SELECT {seed_day}, '', '', toInt64(0), true
)
GROUP BY day, operation, currency;

CREATE OR REPLACE VIEW {daily}.daily_volumes AS
SELECT day, operation, currency, operations, amount
FROM {daily}.daily_volumes_versions
WHERE (day, version) IN (SELECT day, max(version) FROM {daily}.daily_volumes_versions GROUP BY day)
  AND operations > 0;

-- Transfers: one row per transfer, on its request's day (screening.requests), with its outcome once decided
-- (wallet.events: completed or rejected) and the time to decision.

DROP VIEW IF EXISTS {daily}.daily_transfers{mv};

CREATE TABLE IF NOT EXISTS {daily}.daily_transfers_versions
(
    day          Date,
    version      DateTime64(3, 'UTC'),
    outcome      LowCardinality(String),
    reason_code  LowCardinality(String),
    currency     LowCardinality(String),
    transfers    UInt64,
    amount       Int64,
    decision_avg AggregateFunction(avg, Float64),
    decision_q   AggregateFunction(quantiles(0.5, 0.95), Float64)
)
ENGINE = ReplacingMergeTree(version)
ORDER BY (day, outcome, reason_code, currency);

CREATE MATERIALIZED VIEW IF NOT EXISTS {daily}.daily_transfers{mv}
REFRESH EVERY {every} SECOND APPEND
TO {daily}.daily_transfers_versions
AS
SELECT
    day,
    now64(3, 'UTC')                                              AS version,
    outcome,
    reason_code,
    currency,
    countIf(NOT seed)                                            AS transfers,
    sum(amt)                                                     AS amount,
    avgStateIf(seconds, decided AND NOT seed)                    AS decision_avg,
    quantilesStateIf(0.5, 0.95)(seconds, decided AND NOT seed)   AS decision_q
FROM
(
    SELECT toDate(requested_on) AS day, result AS outcome, reason AS reason_code, cur AS currency, amt, seconds,
           decided, false AS seed
    FROM
    (
        SELECT
            transfer_id,
            countIf(kind = 'requested') > 0                                  AS requested,
            countIf(kind != 'requested') > 0                                 AS decided,
            minIf(at, kind = 'requested')                                    AS requested_on,
            minIf(at, kind != 'requested')                                   AS decided_on,
            if(decided, if(argMinIf(kind, at, kind != 'requested') = 'transfer-completed', 'completed', 'rejected'),
               'pending')                                                    AS result,
            if(decided, argMinIf(rc, at, kind != 'requested'), '')          AS reason,
            anyIf(c, kind = 'requested')                                     AS cur,
            anyIf(a, kind = 'requested')                                     AS amt,
            greatest(dateDiff('millisecond', requested_on, decided_on), 0) / 1000.0 AS seconds
        FROM
        (
            SELECT transfer_id, 'requested' AS kind, occurred_on AS at, amount AS a, currency AS c, '' AS rc
            FROM {facts}.transfer_requests FINAL
            WHERE occurred_on >= {read_from}
            UNION ALL
            SELECT operation_id, operation, occurred_on, amount, currency, reason_code
            FROM {facts}.wallet_operations FINAL
            WHERE operation IN ('transfer-completed', 'transfer-rejected') AND occurred_on >= {read_from}
        )
        GROUP BY transfer_id
    )
    WHERE requested AND toDate(requested_on) >= {first_day}
    UNION ALL
    SELECT {seed_day}, '', '', '', toInt64(0), toFloat64(0), false, true
)
GROUP BY day, outcome, reason_code, currency;

CREATE OR REPLACE VIEW {daily}.daily_transfers AS
SELECT day, outcome, reason_code, currency, transfers, amount, decision_avg, decision_q
FROM {daily}.daily_transfers_versions
WHERE (day, version) IN (SELECT day, max(version) FROM {daily}.daily_transfers_versions GROUP BY day)
  AND transfers > 0;

-- KYC: one row per registered customer, grouped by registration day (a cohort): where the customer stands now (the
-- latest of created/updated = pending, verified, rejected), whether it was deleted, and the time from registration
-- to the first decision.

DROP VIEW IF EXISTS {daily}.daily_kyc{mv};

CREATE TABLE IF NOT EXISTS {daily}.daily_kyc_versions
(
    day          Date,
    version      DateTime64(3, 'UTC'),
    registered   UInt64,
    verified     UInt64,
    rejected     UInt64,
    pending      UInt64,
    deleted      UInt64,
    decision_avg AggregateFunction(avg, Float64),
    decision_q   AggregateFunction(quantiles(0.5, 0.95), Float64)
)
ENGINE = ReplacingMergeTree(version)
ORDER BY day;

CREATE MATERIALIZED VIEW IF NOT EXISTS {daily}.daily_kyc{mv}
REFRESH EVERY {every} SECOND APPEND
TO {daily}.daily_kyc_versions
AS
SELECT
    day,
    now64(3, 'UTC')                                           AS version,
    countIf(NOT seed)                                         AS registered,
    countIf(state = 'verified')                               AS verified,
    countIf(state = 'rejected')                               AS rejected,
    countIf(state = 'pending')                                AS pending,
    countIf(is_deleted)                                       AS deleted,
    avgStateIf(seconds, decided AND NOT seed)                 AS decision_avg,
    quantilesStateIf(0.5, 0.95)(seconds, decided AND NOT seed) AS decision_q
FROM
(
    SELECT toDate(registered_on) AS day, state, is_deleted, decided, seconds, false AS seed
    FROM
    (
        SELECT
            customer_id,
            countIf(event_name = 'kyc.customer-created.v1') > 0                                  AS was_created,
            minIf(occurred_on, event_name = 'kyc.customer-created.v1')                           AS registered_on,
            countIf(event_name IN ('kyc.customer-verified.v1', 'kyc.customer-rejected.v1')) > 0  AS decided,
            minIf(occurred_on, event_name IN ('kyc.customer-verified.v1', 'kyc.customer-rejected.v1')) AS decided_on,
            argMaxIf(event_name, occurred_on, event_name IN ('kyc.customer-created.v1', 'kyc.customer-updated.v1',
                     'kyc.customer-verified.v1', 'kyc.customer-rejected.v1'))                    AS last_step,
            multiIf(last_step = 'kyc.customer-verified.v1', 'verified',
                    last_step = 'kyc.customer-rejected.v1', 'rejected', 'pending')               AS state,
            countIf(event_name = 'kyc.customer-deleted.v1') > 0                                  AS is_deleted,
            greatest(dateDiff('millisecond', registered_on, decided_on), 0) / 1000.0             AS seconds
        FROM {facts}.customer_events FINAL
        WHERE occurred_on >= {read_from}
        GROUP BY customer_id
    )
    WHERE was_created AND toDate(registered_on) >= {first_day}
    UNION ALL
    SELECT {seed_day}, '', false, false, toFloat64(0), true
)
GROUP BY day;

CREATE OR REPLACE VIEW {daily}.daily_kyc AS
SELECT day, registered, verified, rejected, pending, deleted, decision_avg, decision_q
FROM {daily}.daily_kyc_versions
WHERE (day, version) IN (SELECT day, max(version) FROM {daily}.daily_kyc_versions GROUP BY day)
  AND registered > 0;

-- Payouts: one row per withdrawal sent to Payout, on its request's day (payout.requests; amount and currency), with
-- its result once Payout answered (payout.results; attempts and reason). Latency is request to result.

DROP VIEW IF EXISTS {daily}.daily_payouts{mv};

CREATE TABLE IF NOT EXISTS {daily}.daily_payouts_versions
(
    day          Date,
    version      DateTime64(3, 'UTC'),
    outcome      LowCardinality(String),
    reason_code  LowCardinality(String),
    currency     LowCardinality(String),
    payouts      UInt64,
    amount       Int64,
    attempts     UInt64,
    max_attempts UInt32,
    latency_avg  AggregateFunction(avg, Float64),
    latency_q    AggregateFunction(quantiles(0.5, 0.95), Float64)
)
ENGINE = ReplacingMergeTree(version)
ORDER BY (day, outcome, reason_code, currency);

CREATE MATERIALIZED VIEW IF NOT EXISTS {daily}.daily_payouts{mv}
REFRESH EVERY {every} SECOND APPEND
TO {daily}.daily_payouts_versions
AS
SELECT
    day,
    now64(3, 'UTC')                                              AS version,
    outcome,
    reason_code,
    currency,
    countIf(NOT seed)                                            AS payouts,
    sum(amt)                                                     AS amount,
    sum(toUInt64(tries))                                         AS attempts,
    max(tries)                                                   AS max_attempts,
    avgStateIf(seconds, decided AND NOT seed)                    AS latency_avg,
    quantilesStateIf(0.5, 0.95)(seconds, decided AND NOT seed)   AS latency_q
FROM
(
    SELECT toDate(requested_on) AS day, result AS outcome, reason AS reason_code, cur AS currency, amt, tries,
           seconds, decided, false AS seed
    FROM
    (
        SELECT
            withdrawal_id,
            countIf(kind = 'requested') > 0                                  AS requested,
            countIf(kind != 'requested') > 0                                 AS decided,
            minIf(at, kind = 'requested')                                    AS requested_on,
            minIf(at, kind != 'requested')                                   AS decided_on,
            if(decided, argMinIf(kind, at, kind != 'requested'), 'pending')  AS result,
            if(decided, argMinIf(rc, at, kind != 'requested'), '')          AS reason,
            anyIf(c, kind = 'requested')                                     AS cur,
            anyIf(a, kind = 'requested')                                     AS amt,
            if(decided, argMinIf(n, at, kind != 'requested'), toUInt32(0))   AS tries,
            greatest(dateDiff('millisecond', requested_on, decided_on), 0) / 1000.0 AS seconds
        FROM
        (
            SELECT withdrawal_id, 'requested' AS kind, occurred_on AS at, amount AS a, currency AS c, '' AS rc,
                   toUInt32(0) AS n
            FROM {facts}.payout_requests FINAL
            WHERE occurred_on >= {read_from}
            UNION ALL
            SELECT withdrawal_id, outcome, occurred_on, toInt64(0), '', reason_code, attempts
            FROM {facts}.payout_results FINAL
            WHERE occurred_on >= {read_from}
        )
        GROUP BY withdrawal_id
    )
    WHERE requested AND toDate(requested_on) >= {first_day}
    UNION ALL
    SELECT {seed_day}, '', '', '', toInt64(0), toUInt32(0), toFloat64(0), false, true
)
GROUP BY day, outcome, reason_code, currency;

CREATE OR REPLACE VIEW {daily}.daily_payouts AS
SELECT day, outcome, reason_code, currency, payouts, amount, attempts, max_attempts, latency_avg, latency_q
FROM {daily}.daily_payouts_versions
WHERE (day, version) IN (SELECT day, max(version) FROM {daily}.daily_payouts_versions GROUP BY day)
  AND payouts > 0;

-- Screenings: one row per screening (a check of a customer's details or of a transfer).

DROP VIEW IF EXISTS {daily}.daily_screenings{mv};

CREATE TABLE IF NOT EXISTS {daily}.daily_screenings_versions
(
    day         Date,
    version     DateTime64(3, 'UTC'),
    subject     LowCardinality(String),
    outcome     LowCardinality(String),
    reason_code LowCardinality(String),
    screenings  UInt64
)
ENGINE = ReplacingMergeTree(version)
ORDER BY (day, subject, outcome, reason_code);

CREATE MATERIALIZED VIEW IF NOT EXISTS {daily}.daily_screenings{mv}
REFRESH EVERY {every} SECOND APPEND
TO {daily}.daily_screenings_versions
AS
SELECT
    day,
    now64(3, 'UTC')   AS version,
    subject,
    outcome,
    reason_code,
    countIf(NOT seed) AS screenings
FROM
(
    SELECT toDate(first_on) AS day, kind AS subject, res AS outcome, rc AS reason_code, false AS seed
    FROM
    (
        SELECT
            screening_id,
            any(subject_kind) AS kind,
            any(outcome)      AS res,
            any(reason_code)  AS rc,
            min(occurred_on)  AS first_on
        FROM {facts}.screening_results FINAL
        WHERE occurred_on >= {read_from}
        GROUP BY screening_id
    )
    WHERE toDate(first_on) >= {first_day}
    UNION ALL
    SELECT {seed_day}, '', '', '', true
)
GROUP BY day, subject, outcome, reason_code;

CREATE OR REPLACE VIEW {daily}.daily_screenings AS
SELECT day, subject, outcome, reason_code, screenings
FROM {daily}.daily_screenings_versions
WHERE (day, version) IN (SELECT day, max(version) FROM {daily}.daily_screenings_versions GROUP BY day)
  AND screenings > 0;
