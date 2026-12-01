<#
.SYNOPSIS
Updates bBasket to an exact version with an automatic pre-update backup and automatic rollback on failure.

.DESCRIPTION
1. reads the installed version; 2. pulls the target images (no downtime; a failed pull changes nothing);
3. takes a consistent backup and keeps the app stopped; 4. runs the migration with the target version (owner role);
5. starts the target version and checks readiness and smoke (login page 200, /api/v1/ready 200);
6. on any failure after the backup: restores database and files from that backup, starts the previous version and
verifies it. Docker volumes are never deleted. Exit code 0 = updated, 1 = failed and rolled back, 2 = rollback failed
(the backup folder is printed for a manual Restore-BBasket.ps1).
#>
[CmdletBinding()]
param(
    [Parameter(Mandatory)][string]$Version,
    [string]$PrivateDirectory, [string]$ProjectName, [string]$BackupRoot,
    [switch]$SkipPull
)
$ErrorActionPreference = 'Stop'
. (Join-Path $PSScriptRoot 'BBasket.Common.ps1')
$Context = Get-InstalledContext $PrivateDirectory $ProjectName
if ($Version -notmatch '^[0-9A-Za-z][0-9A-Za-z._-]{0,127}$' -or $Version -eq 'latest') { throw "Invalid or unpinned version '$Version'." }
$previous = Get-InstalledVersion $Context
if (-not $previous) { $previous = $Context.Values['BBASKET_VERSION'] }
if (-not $BackupRoot) { $BackupRoot = Join-Path (Split-Path $Context.Private -Parent) "backups-$($Context.Project)" }
$BackupRoot = $ExecutionContext.SessionState.Path.GetUnresolvedProviderPathFromPSPath($BackupRoot)
Write-Step "Installed version: $previous  ->  target: $Version"

function Set-TargetVersion([string]$Value) {
    Set-EnvValues $Context.EnvFile @{ BBASKET_VERSION = $Value }
    $script:Context = Get-InstalledContext $Context.Private $Context.Project
}

# 2. Pull first: nothing is stopped or changed when the target does not exist.
Set-TargetVersion $Version
try {
    if ($SkipPull) {
        foreach ($service in 'api', 'web') {
            $image = Get-ComposeImage $Context $service
            & docker image inspect $image *> $null
            if ($LASTEXITCODE -ne 0) { throw "Image $image is not present locally (-SkipPull)." }
        }
    } else {
        Write-Step 'Pulling target images'
        Invoke-Compose $Context @('pull', 'api', 'web')
    }
} catch {
    Set-TargetVersion $previous
    Write-Host "Update aborted before any change: $($_.Exception.Message) Version $previous keeps running." -ForegroundColor Red
    exit 1
}

# 3. Backup, app stays stopped for the whole update.
Set-TargetVersion $previous
$backup = Invoke-BBasketBackup -Context $Context -BackupRoot $BackupRoot -KeepStopped
$manifest = Test-BackupFolder $backup
Write-Host "Pre-update backup verified: $backup"

try {
    Set-TargetVersion $Version
    Write-Step 'Migrating the database with the target version'
    Invoke-Compose $Context @('run', '--rm', 'migrate')
    Write-Step 'Starting the target version'
    Invoke-Compose $Context @('up', '-d', '--wait', '--wait-timeout', '150', '--pull', 'never')
    $smoke = Wait-BBasketReady $Context 120
    Set-InstalledVersion $Context $Version
    Write-Host "Updated to $Version (login page $($smoke['/accedi']), ready $($smoke['/api/v1/ready'])). Backup kept: $backup" -ForegroundColor Green
    exit 0
} catch {
    Write-Host "Update failed: $($_.Exception.Message)" -ForegroundColor Red
    Write-Step "Rolling back to $previous from $backup"
    try {
        Set-TargetVersion $previous
        Invoke-Compose $Context @('stop', 'web', 'api') -IgnoreExitCode
        Invoke-BBasketRestoreData -Context $Context -BackupDirectory $backup -Manifest $manifest
        $smoke = Wait-BBasketReady $Context 120
        Set-InstalledVersion $Context $previous
        Write-Host "Rolled back: version $previous is ready (login page $($smoke['/accedi']), ready $($smoke['/api/v1/ready']))." -ForegroundColor Yellow
        exit 1
    } catch {
        Write-Host "ROLLBACK FAILED: $($_.Exception.Message)" -ForegroundColor Red
        Write-Host "Restore manually: ./Restore-BBasket.ps1 -BackupPath '$backup' -Confirm" -ForegroundColor Red
        exit 2
    }
}
