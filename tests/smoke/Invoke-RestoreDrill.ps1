<#
.SYNOPSIS
Backup and actual restore drill on local Docker with the fake AI provider and synthetic data (T34).

.DESCRIPTION
Starts an isolated Compose project (own name, HTTPS port and edge subnet), seeds synthetic data (manual receipts, a stored
original, a revoked Price contribution), runs deploy/local/Backup-Local.ps1, destroys the stack and its volumes, restores
into a NEW project with deploy/local/Restore-Local.ps1 -Start, and verifies data, blobs, the session key ring and that the
revoked sources stay revoked. With -SourceApiImage (an API image built from an older commit) the source stack runs the older
schema, so the restore also proves that pending migrations upgrade restored data.
Pick a port, subnet and proxy IP that no running stack uses. Secrets live in -PrivateRoot (outside the repository).

.PARAMETER PrivateRoot     Existing empty or new directory outside the repository for secrets, state and the backup set.
.PARAMETER SourceApiImage  Optional older API image for the source stack (migration upgrade proof).
#>
param(
    [Parameter(Mandatory)][string]$PrivateRoot,
    [int]$Port = 58491,
    [string]$Subnet = '172.30.254.0/24',
    [string]$ProxyIp = '172.30.254.10',
    [string]$SourceApiImage,
    [switch]$SkipBuild
)

$ErrorActionPreference = 'Stop'
$PSNativeCommandUseErrorActionPreference = $true
$repository = (Resolve-Path (Join-Path $PSScriptRoot '../..')).Path
$root = $ExecutionContext.SessionState.Path.GetUnresolvedProviderPathFromPSPath($PrivateRoot)
New-Item -ItemType Directory -Path $root -Force | Out-Null
$secrets = Join-Path $root 'secrets'
$backup = Join-Path $root 'backup'
$tag = [guid]::NewGuid().ToString('N').Substring(0, 8)
$source = "bbasket-t34-src-$tag"
$restored = "bbasket-t34-restored-$tag"
$apiImage = "bbasket-t34-api:drill"
$webImage = "bbasket-t34-web:drill"
$sourceApi = if ($SourceApiImage) { $SourceApiImage } else { $apiImage }
$override = Join-Path $root "override-$tag.yaml"
$state = Join-Path $secrets 'drill-state.json'
$origin = "https://localhost:$Port"

function New-Override([string]$ApiImage) {
    $path = Join-Path $root "override-$ApiImage".Replace(':', '-').Replace('/', '-')
    @"
services:
  migrate:
    image: $ApiImage
  api:
    image: $ApiImage
  web:
    image: $webImage
"@ | Set-Content -LiteralPath "$path.yaml" -Encoding utf8
    return "$path.yaml"
}

function Use-Stack([string]$ApiImage) {
    $env:COMPOSE_PATH_SEPARATOR = ';'
    $env:COMPOSE_FILE = (Join-Path $repository 'compose.yaml') + ';' + (Join-Path $repository 'tests/smoke/compose.fake.yaml') + ';' + (New-Override $ApiImage)
    $env:BBASKET_PRIVATE_DIR = $secrets
    $env:BBASKET_HTTPS_PORT = [string]$Port
    $env:BBASKET_HTTPS_BIND = '127.0.0.1'
    $env:BBASKET_PUBLIC_ORIGIN = $origin
    $env:BBASKET_EDGE_SUBNET = $Subnet
    $env:BBASKET_PROXY_IP = $ProxyIp
    $env:NODE_EXTRA_CA_CERTS = Join-Path $secrets 'tls-root.pem'
    # Several local dev CAs share one subject name; do not let the system store (where other roots may be trusted) win.
    $env:NODE_USE_SYSTEM_CA = '0'
}

function Remove-Stack([string]$Project) {
    docker compose --project-name $Project down --volumes --remove-orphans 2>&1 | Out-Null
}

Push-Location -LiteralPath $repository
try {
    & ./deploy/local/Initialize-LocalDev.ps1 -PrivateDirectory $secrets | Out-Null
    if (-not $SkipBuild) {
        Use-Stack $apiImage
        docker compose --project-name $source build migrate web
    }

    # ---- Source stack: older (or current) API image, fresh volumes, three synthetic accounts ----
    Use-Stack $sourceApi
    docker compose --project-name $source up -d --no-build --wait --wait-timeout 180
    $accounts = @{}
    foreach ($who in 'curator', 'owner', 'keeper') {
        $record = @{
            email = "$who@t34-drill.invalid"
            password = 'Qz8!' + [Convert]::ToHexString([Security.Cryptography.RandomNumberGenerator]::GetBytes(20))
            workspaceId = [guid]::NewGuid().ToString()
            workspaceName = "Synthetic drill $who"
        }
        if ($who -eq 'curator') { $record.capabilities = @('CatalogCurator') }
        $file = Join-Path $secrets "$who.json"
        [IO.File]::WriteAllText($file, ($record | ConvertTo-Json -Compress))
        docker compose --project-name $source run --rm --no-deps -v "${file}:/run/account.json:ro" api --provision-account /run/account.json | Out-Null
        $accounts[$who] = $file
    }
    $before = docker compose --project-name $source exec -T postgres psql --username basket_migrator --dbname basket --tuples-only --no-align `
        --command 'select count(*) || chr(32) || max("MigrationId") from public.__ef_migrations_history'
    Write-Output "Source schema: $before"
    node tests/smoke/restore-drill.mjs seed $origin $state $accounts.curator $accounts.owner $accounts.keeper

    # ---- Backup, destroy, restore into a new project on the current image ----
    & ./deploy/local/Backup-Local.ps1 -Project $source -OutputDirectory $backup
    Remove-Stack $source
    if (docker volume ls --quiet --filter "label=com.docker.compose.project=$source") { throw 'Source volumes still exist.' }
    Write-Output 'Source stack and volumes destroyed.'

    Use-Stack $apiImage
    # Verification (hashes, migration level, row counts, blob hashes) runs before -Start brings up migrate, api and web.
    & ./deploy/local/Restore-Local.ps1 -Project $restored -BackupDirectory $backup -Start
    $after = docker compose --project-name $restored exec -T postgres psql --username basket_migrator --dbname basket --tuples-only --no-align `
        --command 'select count(*) || chr(32) || max("MigrationId") from public.__ef_migrations_history'
    Write-Output "Restored schema after migrate: $after"
    node tests/smoke/restore-drill.mjs verify $origin $state $accounts.curator $accounts.owner $accounts.keeper
    Write-Output 'RESTORE DRILL PASS'
} finally {
    Remove-Stack $source
    Remove-Stack $restored
    Pop-Location
}
