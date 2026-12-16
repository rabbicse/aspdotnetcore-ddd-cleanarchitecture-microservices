-- The audit trail: one row per integration event, never the payload.
--
-- ReplacingMergeTree collapses rows with the same sorting key (source, occurred_on, event_id). A redelivered event
-- has the same three values, so a duplicate insert leaves one row once parts merge; readers use FINAL so they never
-- see the duplicate before that. Rows are never updated or deleted: the application user is granted INSERT and
-- SELECT only (see devops/clickhouse/audit-init.sh).
CREATE TABLE IF NOT EXISTS audit_events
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

    INDEX idx_event_id   event_id   TYPE bloom_filter GRANULARITY 1,
    INDEX idx_subject_id subject_id TYPE bloom_filter GRANULARITY 1
)
ENGINE = ReplacingMergeTree
PARTITION BY toYYYYMM(occurred_on)
ORDER BY (source, occurred_on, event_id)
