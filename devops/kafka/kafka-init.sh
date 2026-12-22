#!/bin/sh
# Creates every topic listed in topics.txt (the topics of docs/events.md) before any service starts.
# Safe to run on every start: a topic that already exists is left alone. If an existing topic has fewer partitions
# than the file asks for, the script warns instead of adding partitions, because that would move keys to other
# partitions and break per-key ordering; recreate it (down --volumes, or delete the topic) to change it.
# retention.ms (and the optional cleanup.policy column, e.g. "compact") is applied when a topic is created.
#
# Environment:
#   KAFKA_BOOTSTRAP_SERVERS   (default kafka:9092)
#   KAFKA_TOPICS_FILE         (default /kafka-init/topics.txt)
#   KAFKA_REPLICATION_FACTOR  (default 1: the compose broker is a single node; the ha overlay sets 3)
#   KAFKA_MIN_INSYNC_REPLICAS (default unset: the broker default, 1). The ha overlay sets 2: with acks=all a write
#                             needs two of the three replicas, so one broker can be down without losing a write or
#                             stopping producers. Set on new topics, and enforced on existing ones whose replication
#                             factor allows it (an RF 1 topic left from a single-node volume would become unwritable).
#   KAFKA_EXPECTED_BROKERS    (default 1) wait until this many brokers are registered before creating anything, so an
#                             RF 3 topic is not refused while kafka-2 and kafka-3 are still starting
set -eu

bootstrap="${KAFKA_BOOTSTRAP_SERVERS:-kafka:9092}"
topics_file="${KAFKA_TOPICS_FILE:-/kafka-init/topics.txt}"
replication="${KAFKA_REPLICATION_FACTOR:-1}"
min_isr="${KAFKA_MIN_INSYNC_REPLICAS:-}"
expected_brokers="${KAFKA_EXPECTED_BROKERS:-1}"
bin=/opt/kafka/bin
work="$(mktemp -d)"
trap 'rm -rf "$work"' EXIT

# Short client timeouts, so a broker that is still starting fails fast and the loop below retries.
cat > "$work/admin.properties" <<'EOF'
request.timeout.ms=5000
default.api.timeout.ms=10000
EOF

topics() { "$bin/kafka-topics.sh" --bootstrap-server "$bootstrap" --command-config "$work/admin.properties" "$@"; }

# Runs "$@" up to 5 times. The creates and config changes below run in parallel (one JVM each), and on a busy machine
# one can time out ("Timed out waiting for a node assignment") while the cluster is healthy; both are idempotent
# (--if-not-exists, --add-config), so a retry is safe.
retry() {
  n=1
  until "$@"; do
    [ "$n" -ge 5 ] && return 1
    n=$((n + 1))
    sleep 3
  done
}

attempt=1
until topics --describe > "$work/existing.txt" 2> "$work/error.txt"; do
  if [ "$attempt" -ge 60 ]; then
    echo "kafka-init: broker $bootstrap is not reachable" >&2
    cat "$work/error.txt" >&2
    exit 1
  fi
  attempt=$((attempt + 1))
  sleep 2
done

# Every broker must be registered before a topic with replication factor > 1 can be placed.
if [ "$expected_brokers" -gt 1 ]; then
  attempt=1
  while :; do
    brokers="$("$bin/kafka-broker-api-versions.sh" --bootstrap-server "$bootstrap" --command-config "$work/admin.properties" 2>/dev/null \
      | grep -c '(id: ' || true)"
    [ "$brokers" -ge "$expected_brokers" ] && break
    if [ "$attempt" -ge 90 ]; then
      echo "kafka-init: only $brokers of $expected_brokers brokers registered" >&2
      exit 1
    fi
    attempt=$((attempt + 1))
    sleep 2
  done
  echo "kafka-init: $brokers brokers registered"
  topics --describe > "$work/existing.txt"
fi

# "name partitions replication-factor" of every existing topic, from lines like "Topic: x<TAB>TopicId: ..<TAB>PartitionCount: 3<TAB>..".
awk -F '\t' '/PartitionCount:/ {
    name = ""; count = ""; rf = ""
    for (i = 1; i <= NF; i++) {
      if ($i ~ /^Topic: /) { name = substr($i, 8) }
      if ($i ~ /^PartitionCount: /) { count = substr($i, 17) }
      if ($i ~ /^ReplicationFactor: /) { rf = substr($i, 20) }
    }
    if (name != "") print name, count, rf
  }' "$work/existing.txt" > "$work/partitions.txt"

pids=""
# Strip comments and blank lines, then read "topic partitions retention.ms [cleanup.policy]".
sed -e 's/#.*//' -e '/^[[:space:]]*$/d' "$topics_file" > "$work/wanted.txt"
while read -r topic partitions retention policy; do
  current="$(awk -v t="$topic" '$1 == t { print $2 }' "$work/partitions.txt")"
  if [ -n "$current" ]; then
    if [ "$current" -lt "$partitions" ]; then
      echo "kafka-init: WARNING $topic has $current partition(s), topics.txt asks for $partitions (left unchanged)" >&2
    else
      echo "kafka-init: $topic exists ($current partitions)"
    fi
    current_rf="$(awk -v t="$topic" '$1 == t { print $3 }' "$work/partitions.txt")"
    if [ -n "$current_rf" ] && [ "$current_rf" -lt "$replication" ]; then
      echo "kafka-init: WARNING $topic has replication factor $current_rf, KAFKA_REPLICATION_FACTOR is $replication (left unchanged; reassign it or recreate it)" >&2
    fi
    # min.insync.replicas is a topic config, so it follows the setting on every start (idempotent; in parallel, like
    # the creates below).
    if [ -n "$min_isr" ] && [ -n "$current_rf" ] && [ "$current_rf" -ge "$min_isr" ]; then
      (
        retry "$bin/kafka-configs.sh" --bootstrap-server "$bootstrap" --command-config "$work/admin.properties" \
          --alter --entity-type topics --entity-name "$topic" --add-config "min.insync.replicas=$min_isr" \
          > "$work/$topic.log" 2>&1 \
          || { echo "kafka-init: could not set min.insync.replicas on $topic" >&2; cat "$work/$topic.log" >&2; exit 1; }
      ) &
      pids="$pids $!"
    fi
    continue
  fi
  extra=""
  if [ -n "$policy" ]; then extra="--config cleanup.policy=$policy"; fi
  if [ -n "$min_isr" ]; then extra="$extra --config min.insync.replicas=$min_isr"; fi
  # Topics are created in parallel: each kafka-topics.sh call starts a JVM.
  (
    # $extra is unquoted on purpose: empty, or "--config k=v" pairs.
    # shellcheck disable=SC2086
    retry topics --create --if-not-exists --topic "$topic" --partitions "$partitions" \
      --replication-factor "$replication" --config "retention.ms=$retention" $extra > "$work/$topic.log" 2>&1 \
      && echo "kafka-init: created $topic ($partitions partitions, RF $replication${min_isr:+, min.insync.replicas=$min_isr}, retention.ms=$retention${policy:+, cleanup.policy=$policy})" \
      || { echo "kafka-init: could not create $topic" >&2; cat "$work/$topic.log" >&2; exit 1; }
  ) &
  pids="$pids $!"
done < "$work/wanted.txt"

failed=0
for pid in $pids; do
  wait "$pid" || failed=1
done
[ "$failed" -eq 0 ] || exit 1

echo "kafka-init: all topics in $(basename "$topics_file") are ready"
