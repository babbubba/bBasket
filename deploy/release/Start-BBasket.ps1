<#
.SYNOPSIS
Starts the installed bBasket stack (idempotent) and waits until it is ready. Uses images already present locally.
#>
[CmdletBinding()]
param([string]$PrivateDirectory, [string]$ProjectName)
$ErrorActionPreference = 'Stop'
. (Join-Path $PSScriptRoot 'BBasket.Common.ps1')
$Context = Get-InstalledContext $PrivateDirectory $ProjectName
Invoke-Compose $Context @('up', '-d', '--wait', '--wait-timeout', '150', '--pull', 'never')
$smoke = Wait-BBasketReady $Context
Write-Host "bBasket $(Get-InstalledVersion $Context) is running (ready: $($smoke['/api/v1/ready']))." -ForegroundColor Green
