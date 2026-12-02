<#
.SYNOPSIS
Installs (or idempotently re-applies) bBasket from container images.

.DESCRIPTION
Creates the private directory with secrets and certificates only when it does not exist (existing secrets are never
regenerated), writes bbasket.env, pulls the images, runs the database migration with the owner role, starts the stack
and waits for readiness. Re-running with the same version is safe. Volumes are never deleted.

.EXAMPLE
./Install-BBasket.ps1 -Version 0.1.0-beta.1 -BindAddress <IP-LAN-host>      # LAN, TLS name taken from the bind address
./Install-BBasket.ps1 -Version 0.1.0-beta.1 -TlsName bbasket.example.net -Profile Vps -BindAddress 0.0.0.0
./Install-BBasket.ps1 -RenewTls -TlsName <IP-LAN-host>                      # re-issue the server certificate
#>
[CmdletBinding()]
param(
    [string]$Version,
    [string]$ProjectName = 'bbasket',
    [string]$PrivateDirectory,
    [string[]]$TlsName = @(),
    [string]$BindAddress,
    [ValidateRange(1, 65535)][int]$HttpsPort,
    [string]$PublicOrigin,
    [string]$EdgeSubnet,
    [string]$ProxyIp,
    [ValidateSet('Default', 'Vps')][string]$Profile,
    [string]$AiEnvFile,
    [string]$AiKeyFile,
    [string]$Registry,
    [ValidateRange(0, 500)][int]$DbPoolSize,
    [string[]]$ComposeOverride,
    [switch]$SkipPull,
    [switch]$RenewTls
)
$ErrorActionPreference = 'Stop'
. (Join-Path $PSScriptRoot 'BBasket.Common.ps1')

function Get-IPv4Range([string]$Cidr) {
    $parts = $Cidr.Split('/')
    $bytes = [Net.IPAddress]::Parse($parts[0]).GetAddressBytes(); [Array]::Reverse($bytes)
    $start = [BitConverter]::ToUInt32($bytes, 0)
    $mask = if ([int]$parts[1] -eq 0) { [uint32]0 } else { [uint32]([uint32]::MaxValue -shl (32 - [int]$parts[1])) }
    $first = $start -band $mask
    return @($first, ($first -bor (-bnot $mask -band [uint32]::MaxValue)))
}

function Assert-SubnetFree([string]$Cidr) {
    $wanted = Get-IPv4Range $Cidr
    $ids = & docker network ls --quiet
    foreach ($id in $ids) {
        foreach ($subnet in (& docker network inspect $id --format '{{range .IPAM.Config}}{{.Subnet}} {{end}}').Split(' ', [StringSplitOptions]::RemoveEmptyEntries)) {
            if ($subnet -notmatch '^\d+\.\d+\.\d+\.\d+/\d+$') { continue }
            $other = Get-IPv4Range $subnet
            if ($wanted[0] -le $other[1] -and $other[0] -le $wanted[1]) { throw "Edge subnet $Cidr overlaps Docker network subnet $subnet. Pass -EdgeSubnet and -ProxyIp." }
        }
    }
}

Assert-Docker
$Context = Get-BBasketContext -PrivateDirectory $PrivateDirectory -ProjectName $ProjectName
$existing = $Context.Values

if (-not $Version) {
    $bundleVersion = Join-Path $PSScriptRoot 'VERSION'
    if (Test-Path -LiteralPath $bundleVersion) { $Version = ([IO.File]::ReadAllText($bundleVersion)).Trim() }
    elseif ($existing.Contains('BBASKET_VERSION')) { $Version = $existing['BBASKET_VERSION'] }
    else { throw 'Pass -Version (exact image version, for example 0.1.0-beta.1).' }
}
if ($Version -notmatch '^[0-9A-Za-z][0-9A-Za-z._-]{0,127}$' -or $Version -in 'latest') { throw "Invalid or unpinned version '$Version'." }

# ---- Settings (explicit parameters win, then the existing bbasket.env, then defaults) -----------------------------------
$bind = if ($BindAddress) { $BindAddress } elseif ($existing.Contains('BBASKET_HTTPS_BIND')) { $existing['BBASKET_HTTPS_BIND'] } else { '127.0.0.1' }
$port = if ($HttpsPort) { $HttpsPort } elseif ($existing.Contains('BBASKET_HTTPS_PORT')) { [int]$existing['BBASKET_HTTPS_PORT'] } else { 8443 }
$subnet = if ($EdgeSubnet) { $EdgeSubnet } elseif ($existing.Contains('BBASKET_EDGE_SUBNET')) { $existing['BBASKET_EDGE_SUBNET'] } else { '172.30.60.0/24' }
$proxy = if ($ProxyIp) { $ProxyIp } elseif ($existing.Contains('BBASKET_PROXY_IP')) { $existing['BBASKET_PROXY_IP'] } else { '172.30.60.10' }
$profileName = if ($Profile) { $Profile } elseif ($existing.Contains('BBASKET_PROFILE')) { $existing['BBASKET_PROFILE'] } else { 'Default' }
$names = @($TlsName)
if ($names.Count -eq 0 -and $BindAddress -and $BindAddress -notin '0.0.0.0', '::', '127.0.0.1') { $names = @($BindAddress) }
$origin = if ($PublicOrigin) { $PublicOrigin } elseif ($PSBoundParameters.ContainsKey('TlsName') -or $BindAddress) {
    $host_ = if ($names.Count -gt 0) { $names[0] } else { 'localhost' }
    "https://${host_}:$port"
} elseif ($existing.Contains('BBASKET_PUBLIC_ORIGIN')) { $existing['BBASKET_PUBLIC_ORIGIN'] } else { "https://localhost:$port" }
$pool = if ($DbPoolSize) { $DbPoolSize } elseif (-not (Test-Path -LiteralPath $Context.Private) -and $profileName -eq 'Vps') { 10 } else { 0 }

if (-not [IO.Path]::IsPathRooted($Context.Private)) { throw 'Private directory must resolve to an absolute path.' }
if ($Context.Private.StartsWith($PSScriptRoot, [StringComparison]::OrdinalIgnoreCase)) { throw 'Keep the private directory outside the deployment bundle.' }

# ---- Private directory: create once, never regenerate -----------------------------------------------------------------------
$required = 'postgres-password', 'runtime-password', 'migration-connection', 'runtime-connection', 'data-protection.pfx', 'data-protection-password', 'tls-certificate.pem', 'tls-private-key.pem', 'tls-root.pem'
if (Test-Path -LiteralPath $Context.Private) {
    $missing = @($required | Where-Object { -not (Test-Path -LiteralPath (Join-Path $Context.Private $_)) })
    if ($missing.Count -gt 0) { throw "Private directory '$($Context.Private)' exists but is incomplete ($($missing -join ', ')). It will not be regenerated; restore it from a backup." }
    Write-Step "Reusing existing private directory (secrets are kept): $($Context.Private)"
} else {
    if ($RenewTls) { throw 'Nothing to renew: the private directory does not exist.' }
    Write-Step "Creating private directory with new secrets and certificates: $($Context.Private)"
    New-BBasketSecrets $Context.Private $names $pool
}
if ($RenewTls) {
    Write-Step 'Issuing a new server certificate from the existing private CA (trusted devices stay valid)'
    Update-TlsLeaf $Context.Private $names
} elseif ($DbPoolSize) {
    Set-DbPoolSize $Context.Private $DbPoolSize
}

# AI configuration files exist always; defaults use the built-in fake provider (evaluation only).
$aiEnv = Join-Path $Context.Private 'ai.env'; $aiKey = Join-Path $Context.Private 'ai-api-key'
if ($AiEnvFile) { Copy-Item -LiteralPath $AiEnvFile -Destination $aiEnv -Force }
elseif (-not (Test-Path -LiteralPath $aiEnv)) {
    Save-PrivateText $Context.Private 'ai.env' "# Private AI settings (never commit). Ai__Mode=Fake is a built-in test provider; use Ai__Mode=Sparky with Ai__Sparky__* for a real private endpoint.`nAi__Mode=Fake`n"
}
if ($AiKeyFile) { Copy-Item -LiteralPath $AiKeyFile -Destination $aiKey -Force }
elseif (-not (Test-Path -LiteralPath $aiKey)) { Save-PrivateText $Context.Private 'ai-api-key' '' }
# Optional OpenRouter key: an empty placeholder keeps Compose valid; the provider stays off unless Ai__OpenRouter__Enabled=true.
if (-not (Test-Path -LiteralPath (Join-Path $Context.Private 'openrouter-api-key'))) { Save-PrivateText $Context.Private 'openrouter-api-key' '' }

# ---- Environment file ----------------------------------------------------------------------------------------------------------
if (-not $existing.Contains('BBASKET_EDGE_SUBNET') -or $EdgeSubnet) { Assert-SubnetFree $subnet }
$settings = [ordered]@{
    BBASKET_PROJECT_NAME = $Context.Project; BBASKET_VERSION = $Version
    BBASKET_PRIVATE_DIR = (ConvertTo-SlashPath $Context.Private); BBASKET_HTTPS_BIND = $bind; BBASKET_HTTPS_PORT = $port
    BBASKET_PUBLIC_ORIGIN = $origin; BBASKET_EDGE_SUBNET = $subnet; BBASKET_PROXY_IP = $proxy; BBASKET_PROFILE = $profileName
}
if ($Registry) { $settings['BBASKET_REGISTRY'] = $Registry }
if ($ComposeOverride) { $settings['BBASKET_COMPOSE_OVERRIDES'] = ($ComposeOverride | ForEach-Object { ConvertTo-SlashPath $_ }) -join '|' }
Set-EnvValues $Context.EnvFile $settings
$Context = Get-BBasketContext -PrivateDirectory $Context.Private -ProjectName $Context.Project
Invoke-Compose $Context @('config', '--quiet')

# ---- Images, migration, start ---------------------------------------------------------------------------------------------------
if ($SkipPull) {
    foreach ($service in 'api', 'web') {
        $image = Get-ComposeImage $Context $service
        & docker image inspect $image *> $null
        if ($LASTEXITCODE -ne 0) { throw "Image $image is not present locally (-SkipPull)." }
    }
} else {
    Write-Step "Pulling images for version $Version"
    Invoke-Compose $Context @('pull', 'api', 'web', 'postgres')
}
Write-Step 'Starting PostgreSQL'
Invoke-Compose $Context @('up', '-d', '--wait', '--wait-timeout', '150', '--pull', 'never', 'postgres')
Write-Step 'Applying database migrations (owner role)'
Invoke-Compose $Context @('run', '--rm', 'migrate')
Write-Step 'Starting the application'
Invoke-Compose $Context @('up', '-d', '--wait', '--wait-timeout', '150', '--pull', 'never')
if ($RenewTls) { Write-Step 'Reloading the new server certificate'; Invoke-Compose $Context @('restart', 'web') }
$smoke = Wait-BBasketReady $Context
Set-InstalledVersion $Context $Version

Write-Host ''
Write-Host "bBasket $Version is running (login page $($smoke['/accedi']), /api/v1/ready $($smoke['/api/v1/ready']))." -ForegroundColor Green
Write-Host "Open:               $origin"
Write-Host "CA to trust:        $(Join-Path $Context.Private 'tls-root.pem')   (public certificate only)"
Write-Host "Private directory:  $($Context.Private)   (back it up; losing it makes the data unreadable)"
Write-Host 'Next: ./New-BBasketAccount.ps1 to create the first account, then ./Backup-BBasket.ps1.'
