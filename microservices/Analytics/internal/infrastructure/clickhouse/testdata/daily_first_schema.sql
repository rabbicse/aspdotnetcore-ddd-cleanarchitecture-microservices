-- The first daily.sql (before the recent window), kept to test that Migrate replaces it. Do not change.
-- Daily aggregates, database {daily}: derived from the facts, never written by the application.
--
-- Each aggregate is an AggregatingMergeTree table filled by a REFRESHABLE materialized view that recomputes it from
-- the fact tables (read with FINAL) every {refresh} seconds and swaps the result in atomically. Why not incremental
-- materialized views:
--   * an incremental view fires on every INSERT, so a redelivered event would be counted twice, while a refresh reads
--     the de-duplicated facts and can never double count;
--   * the interesting numbers join events that arrive at different times (a transfer's request and its outcome, a
--     payout's request and its result, a customer's registration and decision), and an incremental view only ever
--     sees the block being inserted.
-- Each figure is also computed per business id (transfer, withdrawal, customer, screening) first, so the same fact
-- published twice under two event ids still counts once (docs/idempotency.md, rule 2).
--
-- Counts and sums are SimpleAggregateFunction(sum); durations keep avg and quantile STATES, so the API can merge
-- any range of days exactly (avgMerge, quantilesMerge) instead of averaging daily averages.
--
-- The views are dropped and recreated on every start of the consumer, so a changed query takes effect on deploy. A
-- changed target table needs a new name (for example daily_volumes_v2). This database is disposable: dropping it
-- loses nothing that the next refresh does not rebuild.

CREATE TABLE IF NOT EXISTS {daily}.daily_volumes
(
    day        Date,
    operation  LowCardinality(String),
    currency   LowCardinality(String),
    operations SimpleAggregateFunction(sum, UInt64),
    amount     SimpleAggregateFunction(sum, Int64)
)
ENGINE = AggregatingMergeTree
ORDER BY (day, operation, currency);

DROP VIEW IF EXISTS {daily}.daily_volumes_mv;

CREATE MATERIALIZED VIEW IF NOT EXISTS {daily}.daily_volumes_mv
REFRESH EVERY {refresh} SECOND
TO {daily}.daily_volumes
AS
SELECT
    toDate(first_on) AS day,
    kind             AS operation,
    cur              AS currency,
    count()          AS operations,
    sum(amt)         AS amount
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
    GROUP BY kind, operation_id
)
GROUP BY day, operation, currency;

CREATE TABLE IF NOT EXISTS {daily}.daily_transfers
(
    day          Date,
    outcome      LowCardinality(String),
    reason_code  LowCardinality(String),
    currency     LowCardinality(String),
    transfers    SimpleAggregateFunction(sum, UInt64),
    amount       SimpleAggregateFunction(sum, Int64),
    decision_avg AggregateFunction(avg, Float64),
    decision_q   AggregateFunction(quantiles(0.5, 0.95), Float64)
)
ENGINE = AggregatingMergeTree
ORDER BY (day, outcome, reason_code, currency);

DROP VIEW IF EXISTS {daily}.daily_transfers_mv;

-- One row per transfer: requested (screening.requests) and, once decided, completed or rejected (wallet.events).
-- The day is the request's day (the outcome's when the request is older than the retained history).
CREATE MATERIALIZED VIEW IF NOT EXISTS {daily}.daily_transfers_mv
REFRESH EVERY {refresh} SECOND
TO {daily}.daily_transfers
AS
SELECT
    toDate(if(requested, requested_on, decided_on))                    AS day,
    result                                                             AS outcome,
    reason                                                             AS reason_code,
    cur                                                                AS currency,
    count()                                                            AS transfers,
    sum(amt)                                                           AS amount,
    avgStateIf(seconds, requested AND decided)                         AS decision_avg,
    quantilesStateIf(0.5, 0.95)(seconds, requested AND decided)        AS decision_q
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
        any(c)                                                           AS cur,
        any(a)                                                           AS amt,
        greatest(dateDiff('millisecond', requested_on, decided_on), 0) / 1000.0 AS seconds
    FROM
    (
        SELECT transfer_id, 'requested' AS kind, occurred_on AS at, amount AS a, currency AS c, '' AS rc
        FROM {facts}.transfer_requests FINAL
        UNION ALL
        SELECT operation_id, operation, occurred_on, amount, currency, reason_code
        FROM {facts}.wallet_operations FINAL
        WHERE operation IN ('transfer-completed', 'transfer-rejected')
    )
    GROUP BY transfer_id
)
GROUP BY day, outcome, reason_code, currency;

CREATE TABLE IF NOT EXISTS {daily}.daily_kyc
(
    day          Date,
    registered   SimpleAggregateFunction(sum, UInt64),
    verified     SimpleAggregateFunction(sum, UInt64),
    rejected     SimpleAggregateFunction(sum, UInt64),
    pending      SimpleAggregateFunction(sum, UInt64),
    deleted      SimpleAggregateFunction(sum, UInt64),
    decision_avg AggregateFunction(avg, Float64),
    decision_q   AggregateFunction(quantiles(0.5, 0.95), Float64)
)
ENGINE = AggregatingMergeTree
ORDER BY day;

DROP VIEW IF EXISTS {daily}.daily_kyc_mv;

-- One row per registered customer, grouped by registration day (a cohort): where the customer stands now (the
-- latest of created/updated = pending, verified, rejected), whether it was deleted, and the time from registration
-- to the first decision.
CREATE MATERIALIZED VIEW IF NOT EXISTS {daily}.daily_kyc_mv
REFRESH EVERY {refresh} SECOND
TO {daily}.daily_kyc
AS
SELECT
    toDate(registered_on)                             AS day,
    count()                                           AS registered,
    countIf(state = 'verified')                       AS verified,
    countIf(state = 'rejected')                       AS rejected,
    countIf(state = 'pending')                        AS pending,
    countIf(is_deleted)                               AS deleted,
    avgStateIf(seconds, decided)                      AS decision_avg,
    quantilesStateIf(0.5, 0.95)(seconds, decided)     AS decision_q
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
    GROUP BY customer_id
)
WHERE was_created
GROUP BY day;

CREATE TABLE IF NOT EXISTS {daily}.daily_payouts
(
    day          Date,
    outcome      LowCardinality(String),
    reason_code  LowCardinality(String),
    currency     LowCardinality(String),
    payouts      SimpleAggregateFunction(sum, UInt64),
    amount       SimpleAggregateFunction(sum, Int64),
    attempts     SimpleAggregateFunction(sum, UInt64),
    max_attempts SimpleAggregateFunction(max, UInt32),
    latency_avg  AggregateFunction(avg, Float64),
    latency_q    AggregateFunction(quantiles(0.5, 0.95), Float64)
)
ENGINE = AggregatingMergeTree
ORDER BY (day, outcome, reason_code, currency);

DROP VIEW IF EXISTS {daily}.daily_payouts_mv;

-- One row per withdrawal sent to Payout: requested (payout.requests; amount and currency) and, once Payout answered,
-- succeeded or failed (payout.results; attempts and reason). Latency is request to result.
CREATE MATERIALIZED VIEW IF NOT EXISTS {daily}.daily_payouts_mv
REFRESH EVERY {refresh} SECOND
TO {daily}.daily_payouts
AS
SELECT
    toDate(if(requested, requested_on, decided_on))                AS day,
    result                                                         AS outcome,
    reason                                                         AS reason_code,
    cur                                                            AS currency,
    count()                                                        AS payouts,
    sum(amt)                                                       AS amount,
    sum(toUInt64(tries))                                           AS attempts,
    max(tries)                                                     AS max_attempts,
    avgStateIf(seconds, requested AND decided)                     AS latency_avg,
    quantilesStateIf(0.5, 0.95)(seconds, requested AND decided)    AS latency_q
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
        UNION ALL
        SELECT withdrawal_id, outcome, occurred_on, toInt64(0), '', reason_code, attempts
        FROM {facts}.payout_results FINAL
    )
    GROUP BY withdrawal_id
)
GROUP BY day, outcome, reason_code, currency;

CREATE TABLE IF NOT EXISTS {daily}.daily_screenings
(
    day         Date,
    subject     LowCardinality(String),
    outcome     LowCardinality(String),
    reason_code LowCardinality(String),
    screenings  SimpleAggregateFunction(sum, UInt64)
)
ENGINE = AggregatingMergeTree
ORDER BY (day, subject, outcome, reason_code);

DROP VIEW IF EXISTS {daily}.daily_screenings_mv;

CREATE MATERIALIZED VIEW IF NOT EXISTS {daily}.daily_screenings_mv
REFRESH EVERY {refresh} SECOND
TO {daily}.daily_screenings
AS
SELECT
    toDate(first_on) AS day,
    kind             AS subject,
    res              AS outcome,
    rc               AS reason_code,
    count()          AS screenings
FROM
(
    SELECT
        screening_id,
        any(subject_kind) AS kind,
        any(outcome)      AS res,
        any(reason_code)  AS rc,
        min(occurred_on)  AS first_on
    FROM {facts}.screening_results FINAL
    GROUP BY screening_id
)
GROUP BY day, subject, outcome, reason_code;
