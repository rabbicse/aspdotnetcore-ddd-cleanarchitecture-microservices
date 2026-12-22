#!/bin/sh
# Heals the MinIO cluster after a node or drive comes back (compose.minio.ha.yml, service minio-heal).
#
# An object written while a node was down has a shard missing on that node's drive. MinIO rewrites it when the object
# is next read (heal on read) or when its scanner gets to it, which on a quiet bucket can take hours: until then the
# object has one parity shard less. This loop checks the cluster every MINIO_HEAL_CHECK_SECONDS (default 15) and, when
# every drive is online again after any was offline, runs one recursive heal of the bucket ("mc admin heal -r"),
# which rewrites the missing shards. It also heals once at start (a node may have been down while this was too).
#
# Runs in the pgsty/mc image (sh and coreutils, no sed or grep). Environment: MINIO_ENDPOINT (default
# http://minio:9000), MINIO_ROOT_USER, MINIO_ROOT_PASSWORD, KYC_DOCUMENTS_BUCKET (default kyc-documents),
# MINIO_HEAL_CHECK_SECONDS.
set -u

: "${MINIO_ROOT_USER:?}" "${MINIO_ROOT_PASSWORD:?}"
endpoint="${MINIO_ENDPOINT:-http://minio:9000}"
bucket="${KYC_DOCUMENTS_BUCKET:-kyc-documents}"
interval="${MINIO_HEAL_CHECK_SECONDS:-15}"

until mc alias set local "$endpoint" "$MINIO_ROOT_USER" "$MINIO_ROOT_PASSWORD" > /dev/null 2>&1; do sleep 2; done

heal() {
  echo "minio-heal: $1, healing local/$bucket"
  out="$(mc admin heal -r --quiet "local/$bucket" 2>&1)"; rc=$?
  printf '%s\n' "$out" | tail -n 1
  return $rc
}

# "degraded" until a heal ran with every drive online.
state=degraded
while true; do
  info="$(mc admin info local 2>&1)"
  case "$info" in
    *", 0 drives offline"*)
      if [ "$state" = degraded ]; then
        heal "every drive online" && state=healthy
      fi ;;
    *"drive offline"* | *"drives offline"*)
      if [ "$state" = healthy ]; then echo "minio-heal: a drive is offline, healing when it is back"; fi
      state=degraded ;;
    *) ;; # cluster not reachable: keep the state and ask again
  esac
  sleep "$interval"
done
