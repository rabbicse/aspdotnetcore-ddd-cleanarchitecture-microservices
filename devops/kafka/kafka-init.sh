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
#   KAFKA_REPLICATION_FACTOR  (default 1: the compose broker is a single node)
set -eu

bootstrap="${KAFKA_BOOTSTRAP_SERVERS:-kafka:9092}"
topics_file="${KAFKA_TOPICS_FILE:-/kafka-init/topics.txt}"
replication="${KAFKA_REPLICATION_FACTOR:-1}"
bin=/opt/kafka/bin
work="$(mktemp -d)"
trap 'rm -rf "$work"' EXIT

# Short client timeouts, so a broker that is still starting fails fast and the loop below retries.
cat > "$work/admin.properties" <<'EOF'
request.timeout.ms=5000
default.api.timeout.ms=10000
EOF

topics() { "$bin/kafka-topics.sh" --bootstrap-server "$bootstrap" --command-config "$work/admin.properties" "$@"; }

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

# "name partitions" of every existing topic, from lines like "Topic: x<TAB>TopicId: ..<TAB>PartitionCount: 3<TAB>..".
awk -F '\t' '/PartitionCount:/ {
    name = ""; count = ""
    for (i = 1; i <= NF; i++) {
      if ($i ~ /^Topic: /) { name = substr($i, 8) }
      if ($i ~ /^PartitionCount: /) { count = substr($i, 17) }
    }
    if (name != "") print name, count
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
    continue
  fi
  extra=""
  if [ -n "$policy" ]; then extra="--config cleanup.policy=$policy"; fi
  # Topics are created in parallel: each kafka-topics.sh call starts a JVM.
  (
    # $extra is unquoted on purpose: empty, or one "--config k=v" pair.
    # shellcheck disable=SC2086
    topics --create --if-not-exists --topic "$topic" --partitions "$partitions" \
      --replication-factor "$replication" --config "retention.ms=$retention" $extra > "$work/$topic.log" 2>&1 \
      && echo "kafka-init: created $topic ($partitions partitions, retention.ms=$retention${policy:+, cleanup.policy=$policy})" \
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
