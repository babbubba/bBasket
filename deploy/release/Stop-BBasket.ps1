<#
.SYNOPSIS
Stops bBasket. Data volumes are always kept.
.PARAMETER Down
Also removes the containers and the network (volumes are NOT removed). Without it containers are only stopped.
#>
[CmdletBinding()]
param([string]$PrivateDirectory, [string]$ProjectName, [switch]$Down)
$ErrorActionPreference = 'Stop'
. (Join-Path $PSScriptRoot 'BBasket.Common.ps1')
$Context = Get-InstalledContext $PrivateDirectory $ProjectName
if ($Down) { Invoke-Compose $Context @('down', '--remove-orphans') } else { Invoke-Compose $Context @('stop') }
Write-Host 'bBasket stopped. Data volumes are untouched.' -ForegroundColor Green
