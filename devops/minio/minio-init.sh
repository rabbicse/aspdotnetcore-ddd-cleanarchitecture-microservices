#!/bin/sh
# Prepares MinIO for KYC's documents and photos. Safe to run on every start (idempotent): it creates what is missing
# and resets the service user's secret and policy to the current values, so a change in devops/.env takes effect.
#
#   bucket  kyc-documents   private (no anonymous access), versioned; incomplete multipart uploads are removed after
#                           1 day by the server (MINIO_API_STALE_UPLOADS_EXPIRY in compose.minio.yml)
#   user    kyc-documents   secret KYC_DOCUMENTS_S3_SECRET; policy kyc-documents-rw:
#                           s3:ListBucket on the bucket, s3:GetObject / s3:PutObject / s3:DeleteObject on its objects,
#                           nothing else (no other bucket, no admin API)
#
# Runs in the pgsty/mc image (it has sh, but no sed or grep).
#
# Environment:
#   MINIO_ENDPOINT (default http://minio:9000), MINIO_ROOT_USER, MINIO_ROOT_PASSWORD
#   KYC_DOCUMENTS_S3_SECRET, KYC_DOCUMENTS_BUCKET (default kyc-documents), KYC_DOCUMENTS_S3_ACCESS_KEY (default kyc-documents)
set -eu

: "${MINIO_ROOT_USER:?}" "${MINIO_ROOT_PASSWORD:?}" "${KYC_DOCUMENTS_S3_SECRET:?}"
endpoint="${MINIO_ENDPOINT:-http://minio:9000}"
bucket="${KYC_DOCUMENTS_BUCKET:-kyc-documents}"
user="${KYC_DOCUMENTS_S3_ACCESS_KEY:-kyc-documents}"
policy="${bucket}-rw"
work="$(mktemp -d)"
trap 'rm -rf "$work"' EXIT

attempt=1
until mc alias set local "$endpoint" "$MINIO_ROOT_USER" "$MINIO_ROOT_PASSWORD" > /dev/null 2>&1 \
  && mc ready local > /dev/null 2>&1; do
  if [ "$attempt" -ge 60 ]; then
    echo "minio-init: $endpoint is not reachable, or the root credentials are wrong" >&2
    exit 1
  fi
  attempt=$((attempt + 1))
  sleep 2
done

# Bucket: private, versioned (an overwritten or deleted document can be recovered).
mc mb --ignore-existing "local/$bucket"
mc anonymous set none "local/$bucket"
mc version enable "local/$bucket"

# Abandoned multipart uploads (a client that never finished a large upload) are not a bucket lifecycle rule here:
# MinIO rejects AbortIncompleteMultipartUpload in bucket lifecycle configuration and instead removes stale uploads
# server-wide. compose.minio.yml sets that to one day (MINIO_API_STALE_UPLOADS_EXPIRY=24h).

# Least privilege for the service: its own bucket's objects, nothing else.
cat > "$work/policy.json" <<EOF
{
  "Version": "2012-10-17",
  "Statement": [
    {
      "Effect": "Allow",
      "Action": ["s3:ListBucket"],
      "Resource": ["arn:aws:s3:::${bucket}"]
    },
    {
      "Effect": "Allow",
      "Action": ["s3:GetObject", "s3:PutObject", "s3:DeleteObject"],
      "Resource": ["arn:aws:s3:::${bucket}/*"]
    }
  ]
}
EOF
# "create" replaces an existing policy of the same name; "user add" resets an existing user's secret.
mc admin policy create local "$policy" "$work/policy.json"
mc admin user add local "$user" "$KYC_DOCUMENTS_S3_SECRET" > /dev/null
info="$(mc admin user info local "$user")"
case "$info" in
  *"$policy"*) echo "minio-init: policy $policy already attached to $user" ;;
  *) mc admin policy attach local "$policy" --user "$user" ;;
esac

echo "minio-init: bucket $bucket and user $user are ready"
