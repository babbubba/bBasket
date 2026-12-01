<#
.SYNOPSIS
Consistent backup of a local bBasket Compose stack: PostgreSQL dump + original/derived blobs + Data Protection key ring.

.DESCRIPTION
Quiesces api and web (the API hosts the only Quartz scheduler), dumps the database, archives the receipt-storage and
data-protection volumes at the same point in time, writes a manifest with hashes, row counts and the migration level, then
restarts what it stopped. The private directory (passwords, TLS key, Data Protection certificate) is NOT copied: keep it in a
separate protected location. The manifest holds no secrets and no receipt data, only hashes, counts and object keys' hashes.
Run from any directory. Use the same environment variables (COMPOSE_FILE, BBASKET_PRIVATE_DIR, BBASKET_HTTPS_PORT, ...) that
started the stack.

.PARAMETER Project   Compose project name of the running stack.
.PARAMETER OutputDirectory  New directory for this backup; it must not exist.
.PARAMETER KeepStopped  Leave api and web stopped afterwards.
#>
param(
    [Parameter(Mandatory)][string]$Project,
    [Parameter(Mandatory)][string]$OutputDirectory,
    [switch]$KeepStopped
)

$ErrorActionPreference = 'Stop'
$PSNativeCommandUseErrorActionPreference = $true
$repository = (Resolve-Path (Join-Path $PSScriptRoot '../..')).Path
$target = $ExecutionContext.SessionState.Path.GetUnresolvedProviderPathFromPSPath($OutputDirectory)
if (Test-Path -LiteralPath $target) { throw 'Choose a new backup directory; existing backups are never overwritten.' }

function Invoke-Compose { docker compose --project-name $Project @args }
function Get-VolumeName([string]$Logical) {
    $name = docker volume ls --quiet --filter "label=com.docker.compose.project=$Project" --filter "label=com.docker.compose.volume=$Logical"
    if (-not $name -or @($name).Count -ne 1) { throw "Volume '$Logical' of project '$Project' was not found uniquely." }
    return [string]$name
}
function Get-Sha256([string]$Path) { (Get-FileHash -LiteralPath $Path -Algorithm SHA256).Hash.ToLowerInvariant() }

Push-Location -LiteralPath $repository
$stopped = @()
try {
    New-Item -ItemType Directory -Path $target | Out-Null
    $running = @(Invoke-Compose ps --services --status running)
    if ('postgres' -notin $running) { throw 'The postgres service of this project is not running.' }
    $receiptVolume = Get-VolumeName 'receipt-storage'
    $keyVolume = Get-VolumeName 'data-protection'
    $helperImage = (Invoke-Compose config --images | Where-Object { $_ -like 'postgres:*' } | Select-Object -First 1)

    # Quiesce: no request or Quartz job may write while the database and the blobs are copied.
    foreach ($service in 'web', 'api') {
        if ($service -in $running) { Invoke-Compose stop $service | Out-Null; $stopped += $service }
    }

    $sql = @'
select json_build_object(
  'migrations', (select count(*) from public.__ef_migrations_history),
  'lastMigration', (select max("MigrationId") from public.__ef_migrations_history),
  'tables', (select json_object_agg(t, c) from (
     select table_schema || '.' || table_name as t,
            (xpath('/row/c/text()', query_to_xml(format('select count(*) as c from %I.%I', table_schema, table_name), false, true, '')))[1]::text::bigint as c
     from information_schema.tables
     where table_schema in ('public', 'catalog', 'personal', 'processing', 'quartz') and table_type = 'BASE TABLE'
     order by 1) x)
)
'@
    $inventory = Invoke-Compose exec -T postgres psql --username basket_migrator --dbname basket --tuples-only --no-align --command $sql
    $database = $inventory | ConvertFrom-Json

    # Consistent logical dump (single transaction snapshot) in custom format, copied out of the container.
    Invoke-Compose exec -T postgres pg_dump --username basket_migrator --dbname basket --format=custom --file /tmp/basket.dump
    Invoke-Compose cp postgres:/tmp/basket.dump (Join-Path $target 'database.dump')
    Invoke-Compose exec -T postgres rm -f /tmp/basket.dump

    # Blobs and key ring: tar with numeric owners (the runtime uid owns the files), plus a content hash list of the blobs.
    foreach ($item in @(@{ Name = 'receipt-storage'; Volume = $receiptVolume }, @{ Name = 'data-protection'; Volume = $keyVolume })) {
        docker run --rm --network none --volume "$($item.Volume):/data:ro" --volume "${target}:/backup" $helperImage `
            tar --create --file "/backup/$($item.Name).tar" --numeric-owner --directory /data .
    }
    docker run --rm --network none --volume "${receiptVolume}:/data:ro" --volume "${target}:/backup" $helperImage `
        sh -c 'cd /data && find . -type f -exec sha256sum {} + | sort -k2 > /backup/blobs.sha256'
    $blobCount = @(Get-Content -LiteralPath (Join-Path $target 'blobs.sha256')).Count

    $files = 'database.dump', 'receipt-storage.tar', 'data-protection.tar', 'blobs.sha256'
    $manifest = [ordered]@{
        createdUtc    = [DateTime]::UtcNow.ToString('o')
        project       = $Project
        postgresImage = $helperImage
        migrations    = $database.migrations
        lastMigration = $database.lastMigration
        blobFiles     = $blobCount
        tables        = $database.tables
        files         = [ordered]@{}
    }
    foreach ($name in $files) { $manifest.files[$name] = Get-Sha256 (Join-Path $target $name) }
    $manifest | ConvertTo-Json -Depth 6 | Set-Content -LiteralPath (Join-Path $target 'manifest.json') -Encoding utf8
    Write-Output "Backup written to $target ($blobCount blob files, migration $($database.lastMigration))."
} finally {
    if (-not $KeepStopped -and $stopped.Count -gt 0) {
        [array]::Reverse($stopped)
        Invoke-Compose start @stopped | Out-Null
    }
    Pop-Location
}
