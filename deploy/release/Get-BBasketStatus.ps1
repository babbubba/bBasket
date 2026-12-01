<#
.SYNOPSIS
Shows services, health, versions, readiness and certificate expiry. Exit code 0 only when everything is healthy.
#>
[CmdletBinding()]
param([string]$PrivateDirectory, [string]$ProjectName)
$ErrorActionPreference = 'Stop'
. (Join-Path $PSScriptRoot 'BBasket.Common.ps1')
$Context = Get-InstalledContext $PrivateDirectory $ProjectName
Initialize-ComposeEnvironment $Context
$healthy = $true

Write-Host "Project:           $($Context.Project)"
Write-Host "Private directory: $($Context.Private)"
Write-Host "Profile:           $(if ($Context.Values.Contains('BBASKET_PROFILE')) { $Context.Values['BBASKET_PROFILE'] } else { 'Default' })"
Write-Host "Public origin:     $($Context.Values['BBASKET_PUBLIC_ORIGIN'])"
Write-Host "Installed version: $(Get-InstalledVersion $Context)    (configured: $($Context.Values['BBASKET_VERSION']))"

Write-Host ''
$rows = foreach ($service in 'postgres', 'api', 'web') {
    $id = (& docker @(Get-ComposeArguments $Context) ps --quiet $service 2>$null | Select-Object -First 1)
    if (-not $id) { $healthy = $false; [pscustomobject]@{ Service = $service; State = 'not created'; Health = '-'; ImageVersion = '-'; Image = '-' }; continue }
    $info = (& docker inspect $id | ConvertFrom-Json)[0]
    $health = if ($info.State.PSObject.Properties.Name -contains 'Health' -and $info.State.Health) { $info.State.Health.Status } else { 'n/a' }
    if ($info.State.Status -ne 'running' -or $health -in 'unhealthy', 'starting') { $healthy = $false }
    $labelProperty = if ($info.Config.Labels) { $info.Config.Labels.PSObject.Properties['org.opencontainers.image.version'] } else { $null }
    $label = if ($labelProperty) { $labelProperty.Value } else { $null }
    [pscustomobject]@{ Service = $service; State = $info.State.Status; Health = $health; ImageVersion = $(if ($label) { $label } else { 'n/a' }); Image = $info.Config.Image }
}
$rows | Format-Table -AutoSize | Out-Host

$smoke = Test-BBasketSmoke $Context
foreach ($path in $smoke.Keys) {
    if ($smoke[$path] -ne 200) { $healthy = $false }
    Write-Host ("{0,-16} HTTP {1}" -f $path, $smoke[$path])
}
$expiry = Get-TlsExpiry $Context.Private
if ($expiry) {
    $days = [int]($expiry - [DateTime]::UtcNow).TotalDays
    Write-Host "TLS certificate:   expires $($expiry.ToString('yyyy-MM-dd')) ($days days)"
    if ($days -lt 30) { Write-Warning 'TLS certificate expires soon: run ./Install-BBasket.ps1 -RenewTls -TlsName <host>.' }
}
if ($healthy) { Write-Host 'Status: HEALTHY' -ForegroundColor Green; exit 0 }
Write-Host 'Status: UNHEALTHY' -ForegroundColor Red; exit 1
