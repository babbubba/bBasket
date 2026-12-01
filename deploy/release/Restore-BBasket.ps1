<#
.SYNOPSIS
Restores a backup made by Backup-BBasket.ps1 into the same project, replacing database and file-volume CONTENT.

.DESCRIPTION
Requires -Confirm because current data is overwritten. A safety backup of the current state is taken first (unless
-SkipSafetyBackup). The manifest and every SHA-256 are verified before anything changes. If the private directory does
not exist (new host) it is recreated from the backup. Docker volumes are never deleted; their content is replaced.
The images of the backed-up version are used (pulled unless -SkipPull).
#>
[CmdletBinding()]
param(
    [Parameter(Mandatory)][string]$BackupPath,
    [string]$PrivateDirectory, [string]$ProjectName, [string]$BackupRoot,
    [switch]$Confirm, [switch]$SkipSafetyBackup, [switch]$SkipPull
)
$ErrorActionPreference = 'Stop'
. (Join-Path $PSScriptRoot 'BBasket.Common.ps1')
Assert-Docker
if (-not $Confirm) { throw 'Restore overwrites the current database and files. Re-run with -Confirm to proceed.' }
$backup = (Resolve-Path -LiteralPath $BackupPath).Path
Write-Step 'Verifying the backup (manifest and SHA-256)'
$manifest = Test-BackupFolder $backup

$name = if ($ProjectName) { $ProjectName } else { $manifest.project }
$privateTarget = if ($PrivateDirectory) { $PrivateDirectory } else { Get-DefaultPrivateDirectory $name }
$privateTarget = $ExecutionContext.SessionState.Path.GetUnresolvedProviderPathFromPSPath($privateTarget)
if (-not (Test-Path -LiteralPath $privateTarget)) {
    Write-Step "Recreating the private directory from the backup: $privateTarget"
    New-Item -ItemType Directory -Path $privateTarget | Out-Null
    Copy-Item -Path (Join-Path $backup 'private/*') -Destination $privateTarget -Force
    Set-EnvValues (Join-Path $privateTarget 'bbasket.env') @{ BBASKET_PRIVATE_DIR = (ConvertTo-SlashPath $privateTarget); BBASKET_PROJECT_NAME = $name }
}
$Context = Get-InstalledContext $privateTarget $name

if (-not $SkipSafetyBackup -and (Get-RunningServices $Context).Count -gt 0) {
    if (-not $BackupRoot) { $BackupRoot = Join-Path (Split-Path $Context.Private -Parent) "backups-$($Context.Project)" }
    Write-Step 'Safety backup of the current state'
    $safety = Invoke-BBasketBackup -Context $Context -BackupRoot $BackupRoot -KeepStopped
    Write-Host "Safety backup: $safety"
}

Write-Step "Using images of version $($manifest.version)"
Set-EnvValues $Context.EnvFile @{ BBASKET_VERSION = $manifest.version }
$Context = Get-InstalledContext $privateTarget $name
if (-not $SkipPull) { Invoke-Compose $Context @('pull', 'api', 'web') -IgnoreExitCode }
Invoke-BBasketRestoreData -Context $Context -BackupDirectory $backup -Manifest $manifest
$smoke = Wait-BBasketReady $Context
Set-InstalledVersion $Context $manifest.version
Write-Host "Restore complete: version $($manifest.version) is ready (login page $($smoke['/accedi']), ready $($smoke['/api/v1/ready']))." -ForegroundColor Green
