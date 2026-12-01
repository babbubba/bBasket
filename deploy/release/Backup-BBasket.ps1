<#
.SYNOPSIS
Consistent backup into a timestamped folder: pg_dump (custom format), receipt-storage and data-protection volume archives,
a copy of the private directory (secrets) and a manifest.json with version and SHA-256 of every file.

.DESCRIPTION
web and api are stopped while the dump and file copies are taken, then restarted (unless -KeepStopped). The backup contains
secrets: store it in a location only you can read. The backup folder defaults to a sibling of the private directory and
must not be inside the deployment bundle.
#>
[CmdletBinding()]
param([string]$PrivateDirectory, [string]$ProjectName, [string]$BackupRoot, [switch]$KeepStopped)
$ErrorActionPreference = 'Stop'
. (Join-Path $PSScriptRoot 'BBasket.Common.ps1')
$Context = Get-InstalledContext $PrivateDirectory $ProjectName
if (-not $BackupRoot) { $BackupRoot = Join-Path (Split-Path $Context.Private -Parent) "backups-$($Context.Project)" }
$BackupRoot = $ExecutionContext.SessionState.Path.GetUnresolvedProviderPathFromPSPath($BackupRoot)
if ($BackupRoot.StartsWith($PSScriptRoot, [StringComparison]::OrdinalIgnoreCase)) { throw 'Choose a backup folder outside the deployment bundle.' }
$folder = Invoke-BBasketBackup -Context $Context -BackupRoot $BackupRoot -KeepStopped:$KeepStopped
$manifest = Test-BackupFolder $folder
Write-Host "Backup complete and verified: $folder" -ForegroundColor Green
Write-Host "Version $($manifest.version), $($manifest.files.Count) files, EF migrations applied: $($manifest.efMigrationsApplied)."
Write-Host 'This folder contains secrets. Keep it private.'
