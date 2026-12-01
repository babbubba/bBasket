param(
    [string]$FrontendPath,
    [int]$Port = 58713,
    [string]$ApiBaseImage = 'ghcr.io/babbubba/bbasket-api:0.1.0-beta.1-local',
    [switch]$RebuildWeb,
    [switch]$Recreate
)
# NON TESTATO: scritto in fase di chiusura sessione. Vedi docs/design/handoffs/UI-stack-wc.md.
$ErrorActionPreference = 'Stop'
$repo = (Resolve-Path (Join-Path $PSScriptRoot '../../..')).Path
if (-not $FrontendPath) { $FrontendPath = $repo }
$FrontendPath = (Resolve-Path $FrontendPath).Path
$stackDir = Join-Path $env:LOCALAPPDATA 'bBasket\private\ui-redesign\stack'
$stateFile = Join-Path $stackDir 'stack.json'
$privateDir = Join-Path $stackDir 'secrets'
New-Item -ItemType Directory -Force $stackDir | Out-Null
$subnet = '172.30.87.0/24'; $proxy = '172.30.87.10'
$state = if (Test-Path $stateFile) { Get-Content $stateFile -Raw | ConvertFrom-Json } else { $null }
if ($state -and -not $Recreate) { $project = $state.project; $Port = $state.port }
else { $project = 'bbasket-ui-' + [guid]::NewGuid().ToString('N').Substring(0, 8) }
if (-not $state) {
    if (Get-NetTCPConnection -LocalPort $Port -State Listen -ErrorAction SilentlyContinue) { throw "Porta $Port occupata." }
    foreach ($n in docker network ls -q) {
        $cfg = docker network inspect $n --format '{{range .IPAM.Config}}{{.Subnet}} {{end}}'
        if ($cfg -match [regex]::Escape('172.30.87.')) { throw "Subnet $subnet in uso dalla rete $n." }
    }
}
docker image inspect $ApiBaseImage *> $null
if ($LASTEXITCODE -ne 0) { throw "Immagine API base $ApiBaseImage non presente localmente." }
docker tag $ApiBaseImage bbasket-ui-api:base
$sep = [IO.Path]::PathSeparator
$env:COMPOSE_FILE = (@('compose.yaml', 'tests/smoke/compose.fake.yaml', 'tests/smoke/ui/compose.ui.yaml') -join $sep)
$env:COMPOSE_PATH_SEPARATOR = [string]$sep
$env:BBASKET_PRIVATE_DIR = $privateDir
$env:BBASKET_HTTPS_PORT = [string]$Port
$env:BBASKET_EDGE_SUBNET = $subnet
$env:BBASKET_PROXY_IP = $proxy
$env:BBASKET_FRONTEND_ROOT = $FrontendPath
$env:NODE_EXTRA_CA_CERTS = Join-Path $privateDir 'tls-root.pem'
Push-Location $repo
try {
    $fresh = -not (Test-Path $privateDir)
    if ($fresh) { & ./deploy/local/Initialize-LocalDev.ps1 -PrivateDirectory $privateDir }
    if ($RebuildWeb -or $fresh) {
        docker compose --project-name $project build web
        if ($LASTEXITCODE) { throw 'build web fallita' }
    }
    docker compose --project-name $project up -d --no-build --wait --wait-timeout 180
    if ($LASTEXITCODE) { throw 'up fallito' }
    if ($fresh) {
        $accounts = @{ a = @('CatalogCurator', 'AiConfigurationAdmin'); b = @() }
        foreach ($k in $accounts.Keys) {
            $rec = @{
                email = "$k@ui-redesign.invalid"
                password = 'Qz8!' + [Convert]::ToHexString([Security.Cryptography.RandomNumberGenerator]::GetBytes(20))
                workspaceId = [guid]::NewGuid().ToString(); workspaceName = "Synthetic workspace $k"
                capabilities = @($accounts[$k])
            }
            $f = Join-Path $privateDir "account-$k.json"
            [IO.File]::WriteAllText($f, ($rec | ConvertTo-Json -Compress))
            docker compose --project-name $project run --rm --no-deps -v "${f}:/run/account.json:ro" api --provision-account /run/account.json
            if ($LASTEXITCODE) { throw "provisioning $k fallito" }
        }
    }
    @{ project = $project; port = $Port; url = "https://localhost:$Port"; subnet = $subnet; frontend = $FrontendPath
       accountA = (Join-Path $privateDir 'account-a.json'); accountB = (Join-Path $privateDir 'account-b.json')
       rootCa = (Join-Path $privateDir 'tls-root.pem') } | ConvertTo-Json | Set-Content $stateFile
    Write-Output "Stack UI pronto: https://localhost:$Port (project $project)"
} finally { Pop-Location }
