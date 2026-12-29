<#
.SYNOPSIS
  Compose the KYC stack from overlays and run a docker compose command against it (Windows PowerShell 5.1+ / pwsh).

.DESCRIPTION
  devops\scripts\up.ps1 [overlay ...] [-- <docker compose args>]
  The first argument that is not an overlay name starts the docker compose arguments ("--" is optional).

  Overlays: postgres (default) | mssql | redis | search | minio | identity | wallet | screening | payout | partners | notification | accounting | web | realtime
            | gateway | analytics | audit | observability | loadtest | scylla | shard | scale | ha | all
    "scale" runs every API and worker as several replicas (compose.scale.yml plus compose.<overlay>.scale.yml);
            only the gateway keeps a host port, so reach the services through it.
    "ha"    replicates the infrastructure (compose.ha.yml, compose.eventstore.ha.yml, compose.<overlay>.ha.yml): Kafka,
            PostgreSQL, EventStoreDB, ...
            "all" includes neither; add them: .\devops\scripts\up.ps1 all scale ha
    "redis" switches the cache from DistCache (default) to Redis.
    "mssql" implies "postgres" (background jobs always live in PostgreSQL).
    "minio" adds MinIO object storage (bucket kyc-documents).
    "identity" adds Chabi, the identity provider (+ identity-init: tenant, operator role, wallet-app); with
              "notification" too, Chabi's emails go to the message sandbox.
    "analytics" adds KYC's ClickHouse analytics and the Analytics service (Go consumer + API on :18085).
    "audit" adds the audit trail (Go consumer + API on ClickHouse).
    "wallet", "screening", "payout" add each service's API (:18081, :18082, :18083) and worker.
    "partners" adds Partners.Worker (fake card gateway + fake bank, reached only through Kafka); "wallet" and
              "payout" imply it.
    "screening" implies "search" (sanctions matching on Elasticsearch) and adds Kafka Connect/Debezium (:18084).
    "notification" adds Notification.Worker and the message sandbox (http://localhost:18099, SMTP localhost:11025).
    "accounting" adds the general ledger: Accounting API (:18087) and worker.
    "web" adds the Next.js web client (http://localhost:13080) and implies "gateway" (its only way to the APIs).
    "realtime" adds the WebSocket push service (ws://localhost:18086/ws).
    "gateway" adds the YARP API gateway (http://localhost:18090): /kyc, /wallet, /screening, /payout, /analytics, ...
    "scylla" adds ScyllaDB (CQL localhost:19042) for Wallet's activity feed (GET /api/wallets/{id}/activity) and
              turns the feed on in wallet; with "ha", three nodes and RF 3. Opt-in, not in "all".
    "shard" puts Wallet on two physical shards (postgres-shard-2 with database wallet_02, virtual shards 32-63; with
              "ha" its own standby); implies "wallet". Opt-in, not in "all". Over an existing stack the rows of
              32-63 stay on "wallet" until wallet-reshard moves them ("-- run --rm wallet-reshard move ...").
    "all"   = postgres search minio wallet screening payout partners notification accounting web realtime gateway analytics audit observability
              (identity is opt-in: "all identity" turns auth on)
  Without "-- ...", the command is: up --build --detach --wait

  Set $env:KYC_ENV_FILE to use an env file other than devops\.env.

.EXAMPLE
  .\devops\scripts\up.ps1 postgres search analytics observability
.EXAMPLE
  .\devops\scripts\up.ps1 all -- up -d postgres pgbouncer
.EXAMPLE
  .\devops\scripts\up.ps1 all loadtest -- --profile loadtest run --rm k6
.EXAMPLE
  .\devops\scripts\up.ps1 all -- down --volumes
#>
# No param() block on purpose: every argument (including "--" and docker flags) arrives in $args untouched.
$ErrorActionPreference = 'Stop'

$devopsDir  = Split-Path -Parent $PSScriptRoot
$composeDir = Join-Path $devopsDir 'compose'
$envFile    = if ($env:KYC_ENV_FILE) { $env:KYC_ENV_FILE } else { Join-Path $devopsDir '.env' }

$want = @{ postgres = $false; mssql = $false; redis = $false; search = $false; minio = $false; identity = $false; wallet = $false; screening = $false; payout = $false; partners = $false; notification = $false; accounting = $false; web = $false; realtime = $false; gateway = $false; analytics = $false; audit = $false; observability = $false; loadtest = $false; scylla = $false; shard = $false; scale = $false; ha = $false }
$any = $false
$rest = @()
for ($i = 0; $i -lt $args.Count; $i++) {
    $a = [string]$args[$i]
    if ($a -eq '--') {
        if ($i + 1 -lt $args.Count) { $rest = @($args[($i + 1)..($args.Count - 1)]) }
        break
    }
    switch ($a) {
        'all'  { $want.postgres = $true; $want.search = $true; $want.minio = $true; $want.wallet = $true; $want.screening = $true; $want.payout = $true; $want.partners = $true; $want.notification = $true; $want.accounting = $true; $want.web = $true; $want.realtime = $true; $want.gateway = $true; $want.analytics = $true; $want.audit = $true; $want.observability = $true }
        { $_ -in '-h', '--help', '-?' } { Get-Help $PSCommandPath -Detailed; exit 0 }
        default {
            if (-not $want.ContainsKey($a)) {
                # First word that is not an overlay: it and everything after it go to docker compose.
                # (PowerShell swallows a literal "--" before the script sees it, so this is how
                # "up.ps1 all -- down -v" arrives: as "all down -v".)
                $rest = @($args[$i..($args.Count - 1)])
                break
            }
            $want[$a] = $true
        }
    }
    if ($rest.Count -gt 0) { break }
    $any = $true
}

if (-not $any -or $want.mssql) { $want.postgres = $true }
if (-not $want.postgres -and -not $want.mssql) { $want.postgres = $true }
# Screening matches names on Elasticsearch, which the search overlay provides.
if ($want.screening) { $want.search = $true }
# Top-ups (wallet) and payouts (payout) reach the card gateway and the bank only through Partners, over Kafka.
if ($want.wallet -or $want.payout) { $want.partners = $true }
# The web client reaches KYC, Wallet and Realtime through the API gateway.
if ($want.web) { $want.gateway = $true }
# The second shard is Wallet's (and Wallet needs Partners for its top-ups).
if ($want.shard) { $want.wallet = $true; $want.partners = $true }

if (-not (Test-Path $envFile)) {
    Write-Error "Missing $envFile. Create it first:  Copy-Item devops\.env.example devops\.env  (then replace CHANGE_ME values)"
    exit 1
}

# Order matters: later files override earlier ones (mssql must follow postgres).
$files = @('-f', (Join-Path $composeDir 'compose.yml'))
# ClickHouse serves both analytics and the audit trail; the audit services export traces when observability is on.
# identity after the services: it switches their auth on.
# ScyllaDB for Wallet's activity feed; wallet.scylla turns the feed on (after compose.wallet.yml).
$overlays = @('postgres', 'mssql', 'redis', 'search', 'minio', 'wallet', 'screening', 'payout', 'partners', 'notification', 'accounting', 'web', 'realtime', 'gateway', 'scylla', 'wallet.scylla', 'shard', 'identity')
$want['wallet.scylla'] = $want.wallet -and $want.scylla
foreach ($svc in 'wallet', 'screening', 'payout', 'accounting', 'web', 'realtime', 'gateway') {
    $overlays += "$svc.identity"
    $want["$svc.identity"] = $want[$svc] -and $want.identity
}
# Chabi's emails to the message sandbox (SMTP) instead of its log.
$overlays += 'identity.notification'
$want['identity.notification'] = $want.identity -and $want.notification
if ($want.analytics -or $want.audit) { $overlays += 'clickhouse' }
$overlays += 'analytics', 'audit', 'observability'
# Each service's OTLP export, after compose.observability.yml (the collector) and the service's own file.
foreach ($svc in 'wallet', 'screening', 'payout', 'partners', 'notification', 'accounting') {
    $overlays += "$svc.observability"
    $want["$svc.observability"] = $want[$svc] -and $want.observability
}
if ($want.audit -and $want.observability) { $overlays += 'audit.observability' }
if ($want.analytics -and $want.observability) { $overlays += 'analytics.observability' }
if ($want.realtime -and $want.observability) { $overlays += 'realtime.observability' }
if ($want.gateway -and $want.observability) { $overlays += 'gateway.observability' }
if ($want.scylla -and $want.observability) { $overlays += 'observability.scylla'; $want['observability.scylla'] = $true }
# After compose.analytics.yml, which defines analytics-api.
if ($want.analytics -and $want.identity) { $overlays += 'analytics.identity' }
# Replicated infrastructure, then replicated services: a base file, then each chosen overlay's own file if it has one.
$want['clickhouse'] = $want.analytics -or $want.audit
foreach ($mode in 'ha', 'scale') {
    if (-not $want[$mode]) { continue }
    $overlays += $mode
    # Parts of the base stack (compose.yml) with a file of their own for this mode: compose.eventstore.ha.yml.
    foreach ($base in @('eventstore')) {
        $name = "$base.$mode"
        if (Test-Path (Join-Path $composeDir "compose.$name.yml")) { $overlays += $name; $want[$name] = $true }
    }
    foreach ($svc in 'postgres', 'redis', 'search', 'minio', 'wallet', 'screening', 'payout', 'partners', 'notification', 'accounting', 'web', 'realtime', 'gateway', 'clickhouse', 'analytics', 'audit', 'observability', 'identity', 'scylla', 'shard') {
        $name = "$svc.$mode"
        if ($want[$svc] -and (Test-Path (Join-Path $composeDir "compose.$name.yml"))) { $overlays += $name; $want[$name] = $true }
        # The overlay's exporters and alerts for this mode (e.g. compose.search.observability.ha.yml), with observability.
        $name = "$svc.observability.$mode"
        if ($want[$svc] -and $want.observability -and (Test-Path (Join-Path $composeDir "compose.$name.yml"))) { $overlays += $name; $want[$name] = $true }
    }
}
# Three ScyllaDB nodes: Wallet lists them all, Prometheus scrapes them all.
if ($want.ha -and $want.scylla) {
    $overlays += 'wallet.scylla.ha', 'observability.scylla.ha'
    $want['wallet.scylla.ha'] = $want.wallet
    $want['observability.scylla.ha'] = $want.observability
}
$overlays += 'loadtest'
$want['clickhouse'] = $want.analytics -or $want.audit
$want['audit.observability'] = $want.audit -and $want.observability
$want['analytics.observability'] = $want.analytics -and $want.observability
$want['realtime.observability'] = $want.realtime -and $want.observability
$want['gateway.observability'] = $want.gateway -and $want.observability
$want['analytics.identity'] = $want.analytics -and $want.identity
foreach ($name in $overlays) {
    if ($want[$name]) { $files += @('-f', (Join-Path $composeDir "compose.$name.yml")) }
}

if ($rest.Count -eq 0) { $rest = @('up', '--build', '--detach', '--wait') }

$cmd = @('compose', '--env-file', $envFile) + $files + $rest
Write-Host "+ docker $($cmd -join ' ')"
& docker @cmd
exit $LASTEXITCODE
