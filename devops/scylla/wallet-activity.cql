-- Wallet's activity feed (a CQRS read model; PostgreSQL stays the source of truth). Applied by scylla-init
-- (devops/scylla/scylla-init.sh) after it created the keyspace with NetworkTopologyStrategy and SCYLLA_RF replicas.
-- Idempotent (IF NOT EXISTS). Same statements as WalletActivitySchema.CreateTables in
-- microservices/Wallet/src/Infrastructures/Wallet.Infrastructure/Activity (a unit test keeps them equal).
--
-- activity_by_wallet: partition (wallet, month), rows newest first then by event id. The primary key is the
-- integration event's id and time, so a redelivered or replayed event upserts the same row. No TTL: the feed mirrors
-- the ledger, which keeps its history.
CREATE TABLE IF NOT EXISTS wallet_activity.activity_by_wallet (
    wallet_id uuid,
    month int,
    occurred_at timestamp,
    event_id uuid,
    kind text,
    reference_id uuid,
    counterparty_wallet_id uuid,
    amount bigint,
    balance_change bigint,
    currency text,
    balance_after bigint,
    reason_code text,
    PRIMARY KEY ((wallet_id, month), occurred_at, event_id)
) WITH CLUSTERING ORDER BY (occurred_at DESC, event_id ASC);

-- activity_months: the months a wallet has rows in, newest first (a page that crosses a month reads the next one).
CREATE TABLE IF NOT EXISTS wallet_activity.activity_months (
    wallet_id uuid,
    month int,
    PRIMARY KEY (wallet_id, month)
) WITH CLUSTERING ORDER BY (month DESC);
