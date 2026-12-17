-- Fact tables, database {facts}: one row per integration event, ids, statuses, amounts, reason codes and times only.
--
-- Idempotency: every table is a ReplacingMergeTree whose sorting key ends with event_id, and whose other key columns
-- (event_name, occurred_on) come from the same headers. A redelivered event therefore has the same key and collapses
-- into one row; the aggregates read with FINAL, so they never see the duplicate, even before parts merge.
--
-- The application users are granted CREATE TABLE/INSERT/SELECT (writer) and SELECT (reader) on this database only,
-- so the facts are append only (devops/clickhouse/analytics-init.sh).

CREATE TABLE IF NOT EXISTS {facts}.customer_events
(
    event_id      UUID,
    event_name    LowCardinality(String),
    customer_id   UUID,
    status        LowCardinality(String),
    document_kind LowCardinality(String),
    occurred_on   DateTime64(3, 'UTC'),
    recorded_on   DateTime64(3, 'UTC')
)
ENGINE = ReplacingMergeTree
PARTITION BY toYYYYMM(occurred_on)
ORDER BY (event_name, occurred_on, event_id);

CREATE TABLE IF NOT EXISTS {facts}.wallet_operations
(
    event_id                 UUID,
    event_name               LowCardinality(String),
    operation                LowCardinality(String),
    wallet_id                UUID,
    customer_id              UUID,
    operation_id             UUID,
    counterparty_wallet_id   UUID,
    counterparty_customer_id UUID,
    amount                   Int64,
    currency                 LowCardinality(String),
    reason_code              LowCardinality(String),
    occurred_on              DateTime64(3, 'UTC'),
    recorded_on              DateTime64(3, 'UTC')
)
ENGINE = ReplacingMergeTree
PARTITION BY toYYYYMM(occurred_on)
ORDER BY (event_name, occurred_on, event_id);

CREATE TABLE IF NOT EXISTS {facts}.transfer_requests
(
    event_id              UUID,
    event_name            LowCardinality(String),
    transfer_id           UUID,
    sender_wallet_id      UUID,
    sender_customer_id    UUID,
    recipient_wallet_id   UUID,
    recipient_customer_id UUID,
    amount                Int64,
    currency              LowCardinality(String),
    occurred_on           DateTime64(3, 'UTC'),
    recorded_on           DateTime64(3, 'UTC')
)
ENGINE = ReplacingMergeTree
PARTITION BY toYYYYMM(occurred_on)
ORDER BY (event_name, occurred_on, event_id);

CREATE TABLE IF NOT EXISTS {facts}.payout_requests
(
    event_id      UUID,
    event_name    LowCardinality(String),
    withdrawal_id UUID,
    wallet_id     UUID,
    amount        Int64,
    currency      LowCardinality(String),
    occurred_on   DateTime64(3, 'UTC'),
    recorded_on   DateTime64(3, 'UTC')
)
ENGINE = ReplacingMergeTree
PARTITION BY toYYYYMM(occurred_on)
ORDER BY (event_name, occurred_on, event_id);

CREATE TABLE IF NOT EXISTS {facts}.payout_results
(
    event_id      UUID,
    event_name    LowCardinality(String),
    payout_id     UUID,
    withdrawal_id UUID,
    outcome       LowCardinality(String),
    attempts      UInt32,
    reason_code   LowCardinality(String),
    occurred_on   DateTime64(3, 'UTC'),
    recorded_on   DateTime64(3, 'UTC')
)
ENGINE = ReplacingMergeTree
PARTITION BY toYYYYMM(occurred_on)
ORDER BY (event_name, occurred_on, event_id);

CREATE TABLE IF NOT EXISTS {facts}.screening_results
(
    event_id     UUID,
    event_name   LowCardinality(String),
    screening_id UUID,
    subject_kind LowCardinality(String),
    subject_id   UUID,
    outcome      LowCardinality(String),
    reason_code  LowCardinality(String),
    occurred_on  DateTime64(3, 'UTC'),
    recorded_on  DateTime64(3, 'UTC')
)
ENGINE = ReplacingMergeTree
PARTITION BY toYYYYMM(occurred_on)
ORDER BY (event_name, occurred_on, event_id);
