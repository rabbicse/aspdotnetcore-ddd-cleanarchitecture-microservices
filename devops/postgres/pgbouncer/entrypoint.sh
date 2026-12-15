#!/bin/sh
# PgBouncer entrypoint: renders pgbouncer.ini from the committed template and writes userlist.txt from
# the environment, so no password is ever committed. Then replaces itself with pgbouncer.
set -eu

: "${PGBOUNCER_DB_HOST:?}"
: "${PGBOUNCER_DB_PORT:=5432}"
: "${PGBOUNCER_DB_NAME:?}"
: "${PGBOUNCER_DB_USER:?}"
: "${PGBOUNCER_DB_PASSWORD:?PGBOUNCER_DB_PASSWORD is not set}"
: "${PGBOUNCER_MAX_CLIENT_CONN:=500}"
: "${PGBOUNCER_DEFAULT_POOL_SIZE:=20}"
: "${PGBOUNCER_MIN_POOL_SIZE:=2}"
: "${PGBOUNCER_RESERVE_POOL_SIZE:=5}"
: "${PGBOUNCER_MAX_DB_CONNECTIONS:=60}"

src=/opt/kyc-pgbouncer/pgbouncer.ini.template
conf_dir=/etc/pgbouncer

sed \
  -e "s|@PGBOUNCER_DB_HOST@|${PGBOUNCER_DB_HOST}|g" \
  -e "s|@PGBOUNCER_DB_PORT@|${PGBOUNCER_DB_PORT}|g" \
  -e "s|@PGBOUNCER_DB_NAME@|${PGBOUNCER_DB_NAME}|g" \
  -e "s|@PGBOUNCER_DB_USER@|${PGBOUNCER_DB_USER}|g" \
  -e "s|@PGBOUNCER_MAX_CLIENT_CONN@|${PGBOUNCER_MAX_CLIENT_CONN}|g" \
  -e "s|@PGBOUNCER_DEFAULT_POOL_SIZE@|${PGBOUNCER_DEFAULT_POOL_SIZE}|g" \
  -e "s|@PGBOUNCER_MIN_POOL_SIZE@|${PGBOUNCER_MIN_POOL_SIZE}|g" \
  -e "s|@PGBOUNCER_RESERVE_POOL_SIZE@|${PGBOUNCER_RESERVE_POOL_SIZE}|g" \
  -e "s|@PGBOUNCER_MAX_DB_CONNECTIONS@|${PGBOUNCER_MAX_DB_CONNECTIONS}|g" \
  "$src" > "$conf_dir/pgbouncer.ini"

# userlist.txt: "user" "password". A plain-text password here lets PgBouncer answer the client's SCRAM
# exchange and also log in to PostgreSQL with SCRAM. Double quotes inside the password are doubled.
umask 077
escaped_password=$(printf '%s' "$PGBOUNCER_DB_PASSWORD" | sed 's/"/""/g')
printf '"%s" "%s"\n' "$PGBOUNCER_DB_USER" "$escaped_password" > "$conf_dir/userlist.txt"

echo "pgbouncer: config rendered for database '${PGBOUNCER_DB_NAME}' on ${PGBOUNCER_DB_HOST}:${PGBOUNCER_DB_PORT}"
exec /usr/bin/pgbouncer "$conf_dir/pgbouncer.ini"
