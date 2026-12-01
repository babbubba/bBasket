<#
.SYNOPSIS
Shows service logs (postgres, migrate, api, web). Logs are rotated by Docker (json-file, max-size/max-file from bbasket.env).
#>
[CmdletBinding()]
param(
    [string]$PrivateDirectory, [string]$ProjectName,
    [ValidateSet('postgres', 'migrate', 'api', 'web')][string[]]$Service,
    [int]$Tail = 200, [string]$Since, [switch]$Follow
)
$ErrorActionPreference = 'Stop'
. (Join-Path $PSScriptRoot 'BBasket.Common.ps1')
$Context = Get-InstalledContext $PrivateDirectory $ProjectName
$arguments = @('logs', '--timestamps', '--tail', $Tail)
if ($Since) { $arguments += @('--since', $Since) }
if ($Follow) { $arguments += '--follow' }
if ($Service) { $arguments += $Service }
Invoke-Compose $Context $arguments
