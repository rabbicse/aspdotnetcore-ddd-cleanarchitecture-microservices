#!/bin/sh
# Wallet's second physical shard (overlay "shard", compose.shard.yml; docs/design/11-postgres-sharding-plan.md, S2):
# role "wallet" (WALLET_DB_PASSWORD, the same login as on the first shard) and its database SHARD_DATABASE (default
# wallet_02) on postgres-shard-2, and the rights wallet-reshard needs (S3). Nothing else lives on this server.
#
# Idempotent, and it runs twice over, like init/02-services.sh: by the postgres entrypoint on the first start of an
# empty volume, and by the one-shot "postgres-shard-2-init" on every start (over TCP as the superuser), so the role's
# password follows devops/.env. It only adds: it never drops a role or a database.
#
# Plain "set -e": the postgres entrypoint *sources* this file when it is not executable, and "-u" would leak into it.
set -e

if [ -z "${WALLET_DB_PASSWORD:-}" ]; then
  echo "shard: WALLET_DB_PASSWORD is not set" >&2
  exit 1
fi
shard_db="${SHARD_DATABASE:-wallet_02}"
case "$shard_db" in
  *[!a-z0-9_]*|"") echo "shard: invalid database name '$shard_db'" >&2; exit 1 ;;
esac

psql -v ON_ERROR_STOP=1 -v db="$shard_db" -v pwd="$WALLET_DB_PASSWORD" --username "$POSTGRES_USER" --dbname "$POSTGRES_DB" <<'SQL'
SET password_encryption = 'scram-sha-256';
SELECT 'CREATE ROLE wallet LOGIN' WHERE NOT EXISTS (SELECT FROM pg_roles WHERE rolname = 'wallet') \gexec
ALTER ROLE wallet WITH LOGIN PASSWORD :'pwd';
SELECT format('CREATE DATABASE %I OWNER wallet', :'db') WHERE NOT EXISTS (SELECT FROM pg_database WHERE datname = :'db') \gexec
REVOKE CONNECT, TEMPORARY ON DATABASE :"db" FROM PUBLIC;
GRANT CONNECT, TEMPORARY ON DATABASE :"db" TO wallet;
-- wallet-reshard (S3): this shard publishes or subscribes to the moving virtual shards (as postgres/init/02-services.sh).
ALTER ROLE wallet WITH REPLICATION;
GRANT pg_create_subscription TO wallet;
SQL

psql -v ON_ERROR_STOP=1 --username "$POSTGRES_USER" --dbname "$shard_db" <<'SQL'
ALTER SCHEMA public OWNER TO wallet;
SQL

echo "shard: role 'wallet' and database '$shard_db' ready"
