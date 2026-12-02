# Starts an ISOLATED Compose stack with the OpenRouter provider enabled (and optionally the private Sparky profile for the mixed run)
# and provisions one synthetic admin account. It does NOT run anything paid.
# The OpenRouter key file is only mounted as a Docker secret (Ai__OpenRouter__ApiKey): this script never reads or prints it. Use a key
# dedicated to this test with a spend limit set at OpenRouter, and keep the file outside the repository.
# Usage: ./tests/smoke/live-openrouter/Start-LiveStack.ps1 -OpenRouterKeyFile <file with the key, one line> -Scratch <empty temp dir> [-SparkyProfileDirectory <dir with sparky.env + sparky-api-key>]
# Teardown (only this project): docker compose --project-name <printed project> down --volumes --remove-orphans ; delete <Scratch>/secrets-* and the key file if it was a copy.
param(
    [Parameter(Mandatory)][string]$OpenRouterKeyFile,
    [Parameter(Mandatory)][string]$Scratch,
    [string]$SparkyProfileDirectory,
    [int]$Port = 58462,
    [string]$Subnet = '172.30.252.0/24',
    [string]$ProxyIp = '172.30.252.10',
    [switch]$SkipBuild
)
$ErrorActionPreference = 'Stop'
$PSNativeCommandUseErrorActionPreference = $true
$repo = (Resolve-Path (Join-Path $PSScriptRoot '../../..')).Path
$hex = [guid]::NewGuid().ToString('N').Substring(0, 8)
$project = "bbasket-or08-live-$hex"
$scratchPath = (Resolve-Path $Scratch).Path
$priv = Join-Path $scratchPath "secrets-$hex"
$override = Join-Path $scratchPath "override-$hex.yaml"
$keyFile = ((Resolve-Path $OpenRouterKeyFile).Path) -replace '\\', '/'
if ($keyFile.StartsWith(($repo -replace '\\', '/'), [StringComparison]::OrdinalIgnoreCase)) { throw 'Keep the OpenRouter key file outside the repository.' }
if ((Get-Item -LiteralPath $keyFile).Length -lt 8) { throw 'The OpenRouter key file looks empty.' }

$sparkyEnv = ''
$sparkySecret = ''
$sparkySecretDefinition = ''
if ($SparkyProfileDirectory) {
    $envFile = ((Resolve-Path (Join-Path $SparkyProfileDirectory 'sparky.env')).Path) -replace '\\', '/'
    $sparkyKey = ((Resolve-Path (Join-Path $SparkyProfileDirectory 'sparky-api-key')).Path) -replace '\\', '/'
    $sparkyEnv = "    env_file: $envFile`n"
    $sparkySecret = "      - source: sparky_api_key`n        target: Ai__Sparky__ApiKey`n"
    $sparkySecretDefinition = "  sparky_api_key:`n    file: $sparkyKey`n"
}

# Unique image tags so the user's own bbasket-*:local images are never retagged.
@"
services:
  migrate:
    image: bbasket-or08live-api:$hex
  api:
    image: bbasket-or08live-api:$hex
$sparkyEnv    environment:
      Ai__OpenRouter__Enabled: "true"
      Ai__Sparky__DisableThinking: "true"
    secrets:
      - source: openrouter_api_key
        target: Ai__OpenRouter__ApiKey
$sparkySecret  web:
    image: bbasket-or08live-web:$hex
secrets:
  openrouter_api_key:
    file: $keyFile
$sparkySecretDefinition
"@ | Set-Content $override

$env:COMPOSE_FILE = (Join-Path $repo 'compose.yaml') + ';' + $override
$env:COMPOSE_PATH_SEPARATOR = ';'
$env:BBASKET_PRIVATE_DIR = $priv
$env:BBASKET_HTTPS_PORT = [string]$Port
$env:BBASKET_HTTPS_BIND = '127.0.0.1'
$env:BBASKET_PUBLIC_ORIGIN = "https://localhost:$Port"
$env:BBASKET_EDGE_SUBNET = $Subnet
$env:BBASKET_PROXY_IP = $ProxyIp
Set-Location $repo
& ./deploy/local/Initialize-LocalDev.ps1 -PrivateDirectory $priv

# One synthetic account with a workspace and the AI admin capability (to assign models and read the usage ledger).
$record = @{
    email = 'live@or08-live.invalid'
    password = 'Qz8!' + [Convert]::ToHexString([Security.Cryptography.RandomNumberGenerator]::GetBytes(20))
    workspaceId = [guid]::NewGuid().ToString()
    workspaceName = 'Synthetic workspace OR08'
    capabilities = @('ConfirmReceiptDiscrepancy', 'AiConfigurationAdmin')
}
$account = Join-Path $priv 'live.json'
[IO.File]::WriteAllText($account, ($record | ConvertTo-Json -Compress))

docker compose --project-name $project config --quiet
if (!$SkipBuild) { docker compose --project-name $project build }
docker compose --project-name $project up -d --no-build --wait --wait-timeout 180
docker compose --project-name $project run --rm --no-deps -v "${account}:/run/account.json:ro" api --provision-account /run/account.json
Write-Output "PROJECT=$project"
Write-Output "SECRETS=$priv"
Write-Output "ACCOUNT=$account"
Write-Output "ORIGIN=https://localhost:$Port"
Write-Output "Next: `$env:NODE_EXTRA_CA_CERTS = '$priv/tls-root.pem'; then run Invoke-LiveOpenRouter.ps1 (see tests/smoke/or-transcriber-probe.md). Nothing paid has run yet."
