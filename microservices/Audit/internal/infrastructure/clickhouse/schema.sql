-- The audit trail: one row per integration event, never the payload.
--
-- Idempotency: ReplacingMergeTree collapses rows with the same sorting key (source, occurred_on, event_id). A
-- redelivered event has the same three values, so a duplicate insert leaves one row once parts merge, and readers
-- query with FINAL so they never see the duplicate before that.
--
-- Which row survives: the version column `first_recorded_rank` falls as `recorded_on` rises, and ReplacingMergeTree
-- keeps the highest version, so the FIRST recording of an event wins (its recorded_on and Kafka position), not the
-- latest redelivery. (Without a version column the last inserted row would win; that was audit_events, version 1.)
--
-- Rows are never updated or deleted: the application users are granted CREATE TABLE/INSERT/SELECT and SELECT only
-- (see devops/clickhouse/audit-init.sh). Store.Migrate copies rows from the version 1 table audit_events, if any.
CREATE TABLE IF NOT EXISTS audit_events_v2
(
    event_id        UUID,
    event_name      LowCardinality(String),
    source          LowCardinality(String),
    subject_id      String,
    occurred_on     DateTime64(3, 'UTC'),
    recorded_on     DateTime64(3, 'UTC'),
    topic           LowCardinality(String),
    kafka_partition Int32,
    kafka_offset    Int64,
    trace_id        String,
    -- Computed on insert, never written by the application: 9999999999999 (year 2286 in ms) minus recorded_on in ms.
    first_recorded_rank UInt64 MATERIALIZED toUInt64(9999999999999) - toUInt64(toUnixTimestamp64Milli(recorded_on)),

    INDEX idx_event_id   event_id   TYPE bloom_filter GRANULARITY 1,
    INDEX idx_subject_id subject_id TYPE bloom_filter GRANULARITY 1
)
ENGINE = ReplacingMergeTree(first_recorded_rank)
PARTITION BY toYYYYMM(occurred_on)
ORDER BY (source, occurred_on, event_id)
