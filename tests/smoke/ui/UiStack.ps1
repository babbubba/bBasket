$repository = (Resolve-Path -LiteralPath (Join-Path $PSScriptRoot '../../..')).Path
$worktreeId = (Get-FileHash -InputStream ([IO.MemoryStream]::new([Text.Encoding]::UTF8.GetBytes(
    $repository.ToUpperInvariant())))).Hash.Substring(0, 12).ToLowerInvariant()
$stackDirectory = Join-Path $env:LOCALAPPDATA "bBasket\private\ui-redesign\stacks\$worktreeId"
$statePath = Join-Path $stackDirectory 'stack.json'

function Lock-UiStack {
    [IO.Directory]::CreateDirectory($stackDirectory) | Out-Null
    try { [IO.File]::Open((Join-Path $stackDirectory 'stack.lock'), 'OpenOrCreate', 'ReadWrite', 'None') }
    catch [IO.IOException] { throw 'Another UI stack operation holds the worktree lock.' }
}

function Write-UiJson($Path, $Value) {
    $temporary = "$Path.pending"
    [IO.File]::WriteAllText($temporary, ($Value | ConvertTo-Json -Depth 5))
    [IO.File]::Move($temporary, $Path, $true)
}

function Read-UiState {
    if (-not (Test-Path -LiteralPath $statePath)) { return }
    $state = Get-Content -LiteralPath $statePath -Raw | ConvertFrom-Json -AsHashtable
    if ($state.project -cnotmatch '^bbasket-ui-[a-f0-9]{12}$' -or
        $state.port -isnot [ValueType] -or $state.port -lt 1024 -or $state.port -gt 65535 -or
        $state.subnetIndex -isnot [ValueType] -or $state.subnetIndex -lt 0 -or $state.subnetIndex -gt 255) {
        throw "Invalid UI stack state: $statePath"
    }
    $state
}

function Invoke-UiDocker {
    docker @args
    if ($LASTEXITCODE -ne 0) { throw "Docker $($args[0]) failed (exit $LASTEXITCODE)." }
}

function Assert-LocalUiDocker {
    $endpoint = if ($env:DOCKER_CONTEXT -or -not $env:DOCKER_HOST) {
        $context = Invoke-UiDocker context show
        Invoke-UiDocker context inspect --format '{{.Endpoints.docker.Host}}' $context
    } else { $env:DOCKER_HOST }
    if ($endpoint -notmatch '^npipe://[./]*pipe/' -and $endpoint -notmatch '^tcp://(localhost|127\.0\.0\.1|\[::1\]):\d+$') {
        throw 'Select a local Windows Docker context for the UI stack.'
    }
}

function Invoke-UiCompose {
    Invoke-UiDocker compose --project-name $state.project --project-directory $repository `
        -f (Join-Path $repository 'compose.yaml') -f (Join-Path $PSScriptRoot 'compose.ui.yaml') @args
}

function Set-UiEnvironment($State, $Frontend) {
    $secrets = Join-Path $stackDirectory "$($State.project)\secrets"
    $settings = @{
        COMPOSE_DISABLE_ENV_FILE = '1'
        BBASKET_PRIVATE_DIR = $secrets
        BBASKET_HTTPS_PORT = [string]$State.port
        BBASKET_HTTPS_BIND = '127.0.0.1'
        BBASKET_EDGE_SUBNET = "172.30.$($State.subnetIndex).0/24"
        BBASKET_PROXY_IP = "172.30.$($State.subnetIndex).10"
        BBASKET_PUBLIC_ORIGIN = "https://localhost:$($State.port)"
        BBASKET_FRONTEND_ROOT = $Frontend
        BBASKET_UI_PROJECT = $State.project
    }
    $previous = @{}
    foreach ($name in $settings.Keys) {
        $previous[$name] = [Environment]::GetEnvironmentVariable($name)
        [Environment]::SetEnvironmentVariable($name, $settings[$name])
    }
    $previous
}

function Restore-UiEnvironment($Previous) {
    foreach ($name in $Previous.Keys) { [Environment]::SetEnvironmentVariable($name, $Previous[$name]) }
}
