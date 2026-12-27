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
# Seconds before a server whose login failed is tried again, and DNS cache lifetimes (pgbouncer.ini.template explains).
: "${PGBOUNCER_SERVER_LOGIN_RETRY:=2}"
: "${PGBOUNCER_DNS_NXDOMAIN_TTL:=2}"
: "${PGBOUNCER_DNS_MAX_TTL:=5}"
# Space-separated service databases; role name = database name, password in PGBOUNCER_<NAME>_PASSWORD.
: "${PGBOUNCER_SERVICE_DATABASES:=}"
: "${PGBOUNCER_SERVICE_MAX_DB_CONNECTIONS:=20}"
# Read-only routes (the ha overlay): "<db>_ro" for every database in PGBOUNCER_READONLY_DATABASES, pointing at the hot
# standby PGBOUNCER_READONLY_HOST. Same role and password as "<db>"; the standby is a physical copy, so it has them.
: "${PGBOUNCER_READONLY_DATABASES:=}"
: "${PGBOUNCER_READONLY_HOST:=}"
: "${PGBOUNCER_READONLY_PORT:=5432}"
: "${PGBOUNCER_READONLY_MAX_DB_CONNECTIONS:=20}"
# Databases on other servers (Wallet's second shard, compose.shard.yml): space-separated "alias=host:port/dbname". The
# role is the alias's service (its part before the first "_": wallet_02 and wallet_02_ro log in as "wallet"), which must
# be one of PGBOUNCER_SERVICE_DATABASES, so userlist.txt already has its password; the remote server has the same role.
: "${PGBOUNCER_REMOTE_DATABASES:=}"
: "${PGBOUNCER_REMOTE_MAX_DB_CONNECTIONS:=20}"

src=/opt/kyc-pgbouncer/pgbouncer.ini.template
conf_dir=/etc/pgbouncer

umask 077

# [databases] lines and userlist.txt entries of the service databases.
service_dbs="$conf_dir/service-databases.ini"
service_users="$conf_dir/service-users.txt"
: > "$service_dbs"
: > "$service_users"
for db in $PGBOUNCER_SERVICE_DATABASES; do
  case "$db" in
    *[!a-z0-9_]*) echo "pgbouncer: invalid database name '$db' in PGBOUNCER_SERVICE_DATABASES" >&2; exit 1 ;;
  esac
  var="PGBOUNCER_$(printf '%s' "$db" | tr '[:lower:]' '[:upper:]')_PASSWORD"
  eval "password=\${$var:-}"
  if [ -z "$password" ]; then
    echo "pgbouncer: $var is not set" >&2
    exit 1
  fi
  # No forced "user=": PgBouncer logs in to PostgreSQL as the connecting client, so PostgreSQL's CONNECT rights
  # still decide who may use which database.
  printf '%s = host=%s port=%s dbname=%s max_db_connections=%s\n' \
    "$db" "$PGBOUNCER_DB_HOST" "$PGBOUNCER_DB_PORT" "$db" "$PGBOUNCER_SERVICE_MAX_DB_CONNECTIONS" >> "$service_dbs"
  printf '"%s" "%s"\n' "$db" "$(printf '%s' "$password" | sed 's/"/""/g')" >> "$service_users"
done

if [ -n "$PGBOUNCER_READONLY_DATABASES" ]; then
  : "${PGBOUNCER_READONLY_HOST:?PGBOUNCER_READONLY_HOST is not set (PGBOUNCER_READONLY_DATABASES needs it)}"
  for db in $PGBOUNCER_READONLY_DATABASES; do
    case " $PGBOUNCER_DB_NAME $PGBOUNCER_SERVICE_DATABASES " in
      *" $db "*) ;;
      *) echo "pgbouncer: read-only database '$db' is not one of '$PGBOUNCER_DB_NAME $PGBOUNCER_SERVICE_DATABASES'" >&2; exit 1 ;;
    esac
    printf '%s_ro = host=%s port=%s dbname=%s max_db_connections=%s\n' \
      "$db" "$PGBOUNCER_READONLY_HOST" "$PGBOUNCER_READONLY_PORT" "$db" "$PGBOUNCER_READONLY_MAX_DB_CONNECTIONS" >> "$service_dbs"
  done
fi

for entry in $PGBOUNCER_REMOTE_DATABASES; do
  alias="${entry%%=*}"; target="${entry#*=}"
  host="${target%%:*}"; rest="${target#*:}"; port="${rest%%/*}"; dbname="${rest#*/}"
  service="${alias%%_*}"
  case "$alias$dbname" in
    *[!a-z0-9_]*) echo "pgbouncer: invalid remote database '$entry' (alias=host:port/dbname)" >&2; exit 1 ;;
  esac
  case "$host$port" in
    *[!a-z0-9.-]*) echo "pgbouncer: invalid remote database '$entry' (alias=host:port/dbname)" >&2; exit 1 ;;
  esac
  if [ "$entry" = "$alias" ] || [ "$target" = "$host" ] || [ "$rest" = "$port" ] || [ -z "$dbname" ]; then
    echo "pgbouncer: invalid remote database '$entry' (alias=host:port/dbname)" >&2; exit 1
  fi
  case " $PGBOUNCER_SERVICE_DATABASES " in
    *" $service "*) ;;
    *) echo "pgbouncer: remote database '$alias' needs '$service' in PGBOUNCER_SERVICE_DATABASES (its role)" >&2; exit 1 ;;
  esac
  printf '%s = host=%s port=%s dbname=%s max_db_connections=%s\n' \
    "$alias" "$host" "$port" "$dbname" "$PGBOUNCER_REMOTE_MAX_DB_CONNECTIONS" >> "$service_dbs"
done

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
  -e "s|@PGBOUNCER_SERVER_LOGIN_RETRY@|${PGBOUNCER_SERVER_LOGIN_RETRY}|g" \
  -e "s|@PGBOUNCER_DNS_NXDOMAIN_TTL@|${PGBOUNCER_DNS_NXDOMAIN_TTL}|g" \
  -e "s|@PGBOUNCER_DNS_MAX_TTL@|${PGBOUNCER_DNS_MAX_TTL}|g" \
  -e "/^@PGBOUNCER_SERVICE_DATABASES@\$/{r $service_dbs" -e "d;}" \
  "$src" > "$conf_dir/pgbouncer.ini"

# userlist.txt: "user" "password". A plain-text password here lets PgBouncer answer the client's SCRAM
# exchange and also log in to PostgreSQL with SCRAM. Double quotes inside the password are doubled.
escaped_password=$(printf '%s' "$PGBOUNCER_DB_PASSWORD" | sed 's/"/""/g')
printf '"%s" "%s"\n' "$PGBOUNCER_DB_USER" "$escaped_password" > "$conf_dir/userlist.txt"
cat "$service_users" >> "$conf_dir/userlist.txt"
rm -f "$service_dbs" "$service_users"

echo "pgbouncer: config rendered for databases '${PGBOUNCER_DB_NAME}${PGBOUNCER_SERVICE_DATABASES:+ $PGBOUNCER_SERVICE_DATABASES}' on ${PGBOUNCER_DB_HOST}:${PGBOUNCER_DB_PORT}${PGBOUNCER_READONLY_DATABASES:+, read-only '$PGBOUNCER_READONLY_DATABASES' (as <db>_ro) on ${PGBOUNCER_READONLY_HOST}:${PGBOUNCER_READONLY_PORT}}${PGBOUNCER_REMOTE_DATABASES:+, remote '$PGBOUNCER_REMOTE_DATABASES'}"
exec /usr/bin/pgbouncer "$conf_dir/pgbouncer.ini"
