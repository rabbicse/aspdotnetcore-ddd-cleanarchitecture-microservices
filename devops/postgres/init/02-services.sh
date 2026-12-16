#!/bin/sh
# One database per service: creates an owner role and a database for every planned service, and "identity" for Chabi,
# the identity provider (compose.identity.yml). Role name = database name. Passwords come from <SERVICE>_DB_PASSWORD
# (WALLET_DB_PASSWORD, IDENTITY_DB_PASSWORD, ...); nothing secret is stored in this file.
#
# Idempotent, and it runs twice over:
#   - by the postgres entrypoint (docker-entrypoint-initdb.d) on the first start of an empty volume, and
#   - by the one-shot "postgres-init" service (compose.postgres.yml) on every start, over TCP as the superuser,
#     so an existing volume gets new databases and every service role's password follows devops/.env.
# It only adds: it never drops a role or a database.
#
# Every service database (and "kyc") refuses connections from PUBLIC, so a service role can only connect to its own
# database ("no service reads another's").
#
# Plain "set -e": the postgres entrypoint *sources* this file when it is not executable, and "-u" would leak into it.
set -e

# To add a service: append its name here, add <NAME>_DB_PASSWORD to compose.postgres.yml (postgres, postgres-init and
# pgbouncer) and to devops/.env.example. See docs/wiki/How-to-add-a-service.md.
SERVICE_DATABASES="wallet screening payout notification identity"

for service in $SERVICE_DATABASES; do
  var="$(printf '%s' "$service" | tr '[:lower:]' '[:upper:]')_DB_PASSWORD"
  eval "password=\${$var:-}"
  if [ -z "$password" ]; then
    echo "services: $var is not set" >&2
    exit 1
  fi

  # psql variables (:'pwd', :"db") quote names and the password safely. \gexec runs the CREATE only when needed,
  # because CREATE DATABASE cannot run inside the DO block that would otherwise do it.
  psql -v ON_ERROR_STOP=1 -v db="$service" -v pwd="$password" --username "$POSTGRES_USER" --dbname "$POSTGRES_DB" <<'SQL'
SET password_encryption = 'scram-sha-256';
SELECT format('CREATE ROLE %I LOGIN', :'db') WHERE NOT EXISTS (SELECT FROM pg_roles WHERE rolname = :'db') \gexec
ALTER ROLE :"db" WITH LOGIN PASSWORD :'pwd';
SELECT format('CREATE DATABASE %I OWNER %I', :'db', :'db') WHERE NOT EXISTS (SELECT FROM pg_database WHERE datname = :'db') \gexec
REVOKE CONNECT, TEMPORARY ON DATABASE :"db" FROM PUBLIC;
SQL

  psql -v ON_ERROR_STOP=1 -v db="$service" --username "$POSTGRES_USER" --dbname "$service" <<'SQL'
-- PostgreSQL 15+ no longer lets every role create objects in "public"; the owner of the database should.
ALTER SCHEMA public OWNER TO :"db";
SQL

  echo "services: role and database '$service' ready"
done

# KYC's database (01-kyc.sh) gets the same isolation; its owner "kyc" keeps every right.
psql -v ON_ERROR_STOP=1 --username "$POSTGRES_USER" --dbname "$POSTGRES_DB" <<'SQL'
SELECT 'REVOKE CONNECT, TEMPORARY ON DATABASE kyc FROM PUBLIC' WHERE EXISTS (SELECT FROM pg_database WHERE datname = 'kyc') \gexec
SQL
