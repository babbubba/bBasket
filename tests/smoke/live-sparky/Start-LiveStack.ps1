# Starts an ISOLATED Compose stack wired to the private Sparky profile (no fake provider) and provisions one synthetic account.
# Usage (from anywhere): ./tests/smoke/live-sparky/Start-LiveStack.ps1 -SparkyProfileDirectory <dir with sparky.env + sparky-api-key> -Scratch <empty temp dir>
# Teardown (only this project): docker compose --project-name <printed project> down --volumes --remove-orphans ; then delete <Scratch>/secrets-*.
param(
    [Parameter(Mandatory)][string]$SparkyProfileDirectory,
    [Parameter(Mandatory)][string]$Scratch,
    [int]$Port = 58461,
    [string]$Subnet = '172.30.251.0/24',
    [string]$ProxyIp = '172.30.251.10',
    [switch]$SkipBuild
)
$ErrorActionPreference = 'Stop'
$PSNativeCommandUseErrorActionPreference = $true
$repo = (Resolve-Path (Join-Path $PSScriptRoot '../../..')).Path
$hex = [guid]::NewGuid().ToString('N').Substring(0, 8)
$project = "bbasket-t18-live-$hex"
$priv = Join-Path (Resolve-Path $Scratch).Path "secrets-$hex"
$override = Join-Path $Scratch "override-$hex.yaml"
$envFile = ((Resolve-Path (Join-Path $SparkyProfileDirectory 'sparky.env')).Path) -replace '\\', '/'
$keyFile = ((Resolve-Path (Join-Path $SparkyProfileDirectory 'sparky-api-key')).Path) -replace '\\', '/'

# Unique image tags so the user's own bbasket-*:local images are never retagged.
@"
services:
  migrate:
    image: bbasket-t18live-api:$hex
  api:
    image: bbasket-t18live-api:$hex
    env_file: $envFile
    environment:
      Ai__Sparky__DisableThinking: "true"
    secrets:
      - source: sparky_api_key
        target: Ai__Sparky__ApiKey
  web:
    image: bbasket-t18live-web:$hex
secrets:
  sparky_api_key:
    file: $keyFile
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

# One account with a workspace, receipt-discrepancy confirmation and AI admin (to select the model for the four specialists).
$record = @{
    email = 'live@t18-live.invalid'
    password = 'Qz8!' + [Convert]::ToHexString([Security.Cryptography.RandomNumberGenerator]::GetBytes(20))
    workspaceId = [guid]::NewGuid().ToString()
    workspaceName = 'Synthetic workspace live'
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
Write-Output "Next: set NODE_EXTRA_CA_CERTS=$priv/tls-root.pem and run verify-sparky-compose.mjs (selects the model for the four specialists); then"
Write-Output "  `$env:SPKI = node tests/smoke/live-sparky/spki.mjs $priv/tls-certificate.pem"
Write-Output "  node tests/smoke/live-sparky/receipt-live.mjs https://localhost:$Port $account <photo.jpeg> <playwright-core/index.mjs> <result.json> --interactive"
