<#
.SYNOPSIS
Restore a Backup-Local.ps1 set into a NEW local bBasket Compose project and verify it before anything runs.

.DESCRIPTION
Refuses a project that already has containers or volumes. Starts PostgreSQL on fresh volumes (the init script creates the
roles and schemas), restores the dump, unpacks the blobs and key ring, then verifies the manifest: migration level, row counts
of every table and the sha256 of every blob. The application (migrate, api, web) starts only with -Start, so the operator can
inspect the restored state, re-apply any revocation made after the snapshot, and only then resume Quartz and the API.
Use the SAME private directory (BBASKET_PRIVATE_DIR: passwords, TLS, Data Protection certificate) as the stack that was backed
up, and a project name, port and edge subnet that do not collide with another stack.

.PARAMETER Project         New Compose project name.
.PARAMETER BackupDirectory Directory produced by Backup-Local.ps1.
.PARAMETER Start           After verification, run migrations (--migrate also re-evaluates price sources) and start api and web.
#>
param(
    [Parameter(Mandatory)][string]$Project,
    [Parameter(Mandatory)][string]$BackupDirectory,
    [switch]$Start
)

$ErrorActionPreference = 'Stop'
$PSNativeCommandUseErrorActionPreference = $true
$repository = (Resolve-Path (Join-Path $PSScriptRoot '../..')).Path
$source = (Resolve-Path -LiteralPath $BackupDirectory).Path
$manifest = Get-Content -LiteralPath (Join-Path $source 'manifest.json') -Raw | ConvertFrom-Json

function Invoke-Compose { docker compose --project-name $Project @args }
function Get-VolumeName([string]$Logical) {
    $name = docker volume ls --quiet --filter "label=com.docker.compose.project=$Project" --filter "label=com.docker.compose.volume=$Logical"
    if (-not $name -or @($name).Count -ne 1) { throw "Volume '$Logical' of project '$Project' was not created." }
    return [string]$name
}

Push-Location -LiteralPath $repository
try {
    foreach ($property in $manifest.files.PSObject.Properties) {
        $actual = (Get-FileHash -LiteralPath (Join-Path $source $property.Name) -Algorithm SHA256).Hash.ToLowerInvariant()
        if ($actual -ne $property.Value) { throw "Backup file '$($property.Name)' does not match the manifest hash." }
    }
    Write-Output 'PASS backup files match the manifest.'

    if (@(Invoke-Compose ps --all --quiet).Count -gt 0 -or
        @(docker volume ls --quiet --filter "label=com.docker.compose.project=$Project").Count -gt 0) {
        throw "Project '$Project' already has containers or volumes. Restore only into a new project."
    }
    $helperImage = $manifest.postgresImage

    # Fresh volumes and networks, postgres first: the init script creates roles, grants and the empty schemas.
    Invoke-Compose create postgres api web | Out-Null
    Invoke-Compose up -d --no-deps --wait --wait-timeout 120 postgres | Out-Null

    Invoke-Compose cp (Join-Path $source 'database.dump') postgres:/tmp/basket.dump
    # --clean replaces the empty init schemas; ACLs and default privileges for the runtime role come from the dump.
    Invoke-Compose exec -T postgres pg_restore --username basket_migrator --dbname basket --clean --if-exists --no-owner --exit-on-error /tmp/basket.dump
    Invoke-Compose exec -T postgres rm -f /tmp/basket.dump

    foreach ($name in 'receipt-storage', 'data-protection') {
        docker run --rm --network none --volume "$(Get-VolumeName $name):/data" --volume "${source}:/backup:ro" $helperImage `
            tar --extract --file "/backup/$name.tar" --numeric-owner --same-owner --preserve-permissions --directory /data
    }

    # Verification before anything is started.
    $level = Invoke-Compose exec -T postgres psql --username basket_migrator --dbname basket --tuples-only --no-align `
        --command 'select count(*) || chr(124) || max("MigrationId") from public.__ef_migrations_history'
    if ($level -ne "$($manifest.migrations)|$($manifest.lastMigration)") { throw "Migration level mismatch: $level" }
    Write-Output "PASS migration history ($level)."

    $sql = @'
select json_object_agg(t, c) from (
  select table_schema || '.' || table_name as t,
         (xpath('/row/c/text()', query_to_xml(format('select count(*) as c from %I.%I', table_schema, table_name), false, true, '')))[1]::text::bigint as c
  from information_schema.tables
  where table_schema in ('public', 'catalog', 'personal', 'processing', 'quartz') and table_type = 'BASE TABLE') x
'@
    $restored = (Invoke-Compose exec -T postgres psql --username basket_migrator --dbname basket --tuples-only --no-align --command $sql) | ConvertFrom-Json
    $mismatch = @()
    foreach ($property in $manifest.tables.PSObject.Properties) {
        if ($restored.PSObject.Properties[$property.Name]?.Value -ne $property.Value) { $mismatch += $property.Name }
    }
    if ($mismatch.Count -gt 0) { throw "Row count mismatch in: $($mismatch -join ', ')" }
    Write-Output "PASS row counts of $(@($manifest.tables.PSObject.Properties).Count) tables."

    docker run --rm --network none --volume "$(Get-VolumeName 'receipt-storage'):/data:ro" --volume "${source}:/backup:ro" $helperImage `
        sh -c 'cd /data && sha256sum --check --quiet /backup/blobs.sha256'
    Write-Output "PASS $($manifest.blobFiles) blob hashes."

    if ($Start) {
        Invoke-Compose up -d --no-build --wait --wait-timeout 180
        Write-Output 'Stack started (migrations applied, price sources re-evaluated).'
    } else {
        Write-Output 'Restored and verified. api and web are NOT started; run again with -Start (or docker compose up -d) after reviewing authorizations.'
    }
} finally {
    Pop-Location
}
