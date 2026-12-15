#!/bin/sh
# Runs once, on the first start of an empty data volume (docker-entrypoint-initdb.d).
# Creates the application role and database "kyc". The password comes from KYC_DB_PASSWORD
# (POSTGRES_PASSWORD in devops/.env); nothing secret is stored in this file.
# Plain "set -e": the postgres entrypoint *sources* this file when it is not executable, and "-u" would leak into it.
set -e

: "${KYC_DB_PASSWORD:?KYC_DB_PASSWORD is not set}"

# psql variables (:'pwd') quote the password safely, whatever characters it contains.
psql -v ON_ERROR_STOP=1 -v pwd="$KYC_DB_PASSWORD" --username "$POSTGRES_USER" --dbname "$POSTGRES_DB" <<'SQL'
SET password_encryption = 'scram-sha-256';
CREATE ROLE kyc LOGIN PASSWORD :'pwd';
CREATE DATABASE kyc OWNER kyc;
-- Lets the kyc role read pg_stat_statements / pg_stat_activity for diagnostics.
GRANT pg_monitor TO kyc;
SQL

psql -v ON_ERROR_STOP=1 --username "$POSTGRES_USER" --dbname kyc <<'SQL'
CREATE EXTENSION IF NOT EXISTS pg_stat_statements;
-- PostgreSQL 15+ no longer lets every role create objects in "public"; the owner of the database should.
ALTER SCHEMA public OWNER TO kyc;
SQL

echo "kyc: created role and database 'kyc'"
