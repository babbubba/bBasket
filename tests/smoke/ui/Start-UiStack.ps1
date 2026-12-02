param(
    [string]$FrontendPath,
    [string]$BuiltFrontendPath,
    [ValidateRange(1024, 65535)][int]$Port = 58713,
    [ValidatePattern('^[a-zA-Z0-9][a-zA-Z0-9._:/-]*$')][string]$ApiBaseImage,
    [switch]$RebuildApi,
    [switch]$RebuildWeb,
    [switch]$SkipBuild
)

$ErrorActionPreference = 'Stop'
$PSNativeCommandUseErrorActionPreference = $false
. (Join-Path $PSScriptRoot 'UiStack.ps1')

function ConvertTo-UiIpv4Number([Net.IPAddress]$Address) {
    $bytes = $Address.GetAddressBytes()
    ([uint64]$bytes[0] -shl 24) + ([uint64]$bytes[1] -shl 16) + ([uint64]$bytes[2] -shl 8) + $bytes[3]
}

function Find-UiSubnet {
    $networks = @(Invoke-UiDocker network ls --quiet)
    $existing = foreach ($network in $networks) {
        $ranges = Invoke-UiDocker network inspect $network --format '{{range .IPAM.Config}}{{println .Subnet}}{{end}}'
        foreach ($range in $ranges) {
            if ($range -notmatch '^(\d+\.\d+\.\d+\.\d+)/(\d+)$') { continue }
            [pscustomobject]@{ address = ConvertTo-UiIpv4Number $Matches[1]; prefix = [int]$Matches[2] }
        }
    }
    foreach ($index in (0..255 | Get-Random -Count 256)) {
        $address = ConvertTo-UiIpv4Number "172.30.$index.0"
        $collision = $existing | Where-Object {
            $shift = 32 - [Math]::Min(24, $_.prefix)
            ($address -shr $shift) -eq ($_.address -shr $shift)
        }
        if (-not $collision) { return $index }
    }
    throw 'No free UI edge subnet in 172.30.0.0/16.'
}

function Initialize-UiSecrets($ProjectDirectory) {
    $target = Join-Path $ProjectDirectory 'secrets'
    if (-not (Test-Path -LiteralPath $target)) {
        [IO.Directory]::CreateDirectory($ProjectDirectory) | Out-Null
        $pending = Join-Path $ProjectDirectory ('secrets-pending-' + [guid]::NewGuid().ToString('N'))
        & (Join-Path $repository 'deploy/local/Initialize-LocalDev.ps1') -PrivateDirectory $pending
        [IO.Directory]::Move($pending, $target)
    }
    foreach ($name in @('postgres-password', 'runtime-password', 'migration-connection', 'runtime-connection',
            'data-protection-password', 'data-protection.pfx', 'tls-root.pem', 'tls-certificate.pem', 'tls-private-key.pem')) {
        $file = Get-Item -LiteralPath (Join-Path $target $name) -ErrorAction SilentlyContinue
        if ($file -isnot [IO.FileInfo] -or $file.Length -eq 0) { throw "UI stack secret missing or empty: $name. Restore the original file or retire the UI stack." }
    }
}

function Initialize-UiAccount($Key, $Capabilities, $ProjectDirectory) {
    $path = Join-Path $ProjectDirectory "account-$Key.json"
    if (-not (Test-Path -LiteralPath $path)) {
        Write-UiJson $path @{
            email = "$Key@ui-redesign.invalid"
            password = 'Qz8!' + [Convert]::ToHexString([Security.Cryptography.RandomNumberGenerator]::GetBytes(20))
            workspaceId = [guid]::NewGuid().ToString()
            workspaceName = "Synthetic workspace $Key"
            capabilities = $Capabilities
        }
    }

    $probe = Join-Path $PSScriptRoot 'verify-ui-account.mjs'
    node $probe $statePath $Key
    if ($LASTEXITCODE -eq 3) {
        Invoke-UiCompose run --rm --no-deps --volume "${path}:/run/account.json:ro" api --provision-account /run/account.json
        node $probe $statePath $Key
    }
    if ($LASTEXITCODE -ne 0) { throw "UI account $Key or API contract verification failed (exit $LASTEXITCODE)." }
}

if ($SkipBuild -and ($RebuildApi -or $RebuildWeb -or $BuiltFrontendPath)) { throw 'SkipBuild cannot be used with a rebuild option or BuiltFrontendPath.' }
if ($ApiBaseImage -and $RebuildApi) { throw 'Choose an existing API image or rebuild it from this worktree.' }
if ($BuiltFrontendPath) {
    $BuiltFrontendPath = (Resolve-Path -LiteralPath $BuiltFrontendPath).Path
    foreach ($asset in @('index.html', 'ngsw.json')) {
        if (-not (Test-Path -LiteralPath (Join-Path $BuiltFrontendPath $asset) -PathType Leaf)) {
            throw "BuiltFrontendPath must contain the production Angular browser output ($asset missing)."
        }
    }
}
Assert-LocalUiDocker
$lock = Lock-UiStack
try {
    $state = Read-UiState
    if ($state -and $PSBoundParameters.ContainsKey('Port') -and $Port -ne $state.port) {
        throw "This UI stack uses port $($state.port). Retire it before choosing another port."
    }
    if (-not $FrontendPath) { $FrontendPath = if ($state.frontend) { $state.frontend } else { $repository } }
    $FrontendPath = (Resolve-Path -LiteralPath $FrontendPath).Path
    if (-not (Test-Path -LiteralPath (Join-Path $FrontendPath 'deploy/local/Web.Dockerfile') -PathType Leaf)) {
        throw 'FrontendPath must point to a bBasket worktree with deploy/local/Web.Dockerfile.'
    }
    if (-not $state) {
        $listener = [Net.Sockets.TcpListener]::new([Net.IPAddress]::Loopback, $Port)
        try { $listener.Start() } finally { $listener.Stop() }
        $state = @{
            project = 'bbasket-ui-' + [guid]::NewGuid().ToString('N').Substring(0, 12)
            port = $Port
            subnetIndex = Find-UiSubnet
            frontend = $FrontendPath
        }
        Write-UiJson $statePath $state
    }

    $changedFrontend = $FrontendPath -ne $state.frontend
    if ($SkipBuild -and $changedFrontend) { throw 'A different frontend worktree requires a web image build.' }
    $previous = Set-UiEnvironment $state $FrontendPath
    try {
        $projectDirectory = Join-Path $stackDirectory $state.project
        Initialize-UiSecrets $projectDirectory
        Invoke-UiCompose config --quiet
        if ($ApiBaseImage) {
            Invoke-UiDocker image inspect --format '{{.Id}}' $ApiBaseImage | Out-Null
            Invoke-UiDocker image tag $ApiBaseImage "bbasket-ui-api:$($state.project)"
        }
        foreach ($build in @(
                @{ Service = 'migrate'; Image = "bbasket-ui-api:$($state.project)"; Rebuild = $RebuildApi },
                @{ Service = 'web'; Image = "bbasket-ui-web:$($state.project)"; Rebuild = ($RebuildWeb -or $changedFrontend -or $BuiltFrontendPath) })) {
            docker image inspect $build.Image *> $null
            if ($LASTEXITCODE -eq 0 -and -not $build.Rebuild) { continue }
            if ($SkipBuild) { throw "Required isolated image is absent: $($build.Image)." }
            if ($build.Service -eq 'web' -and $BuiltFrontendPath) {
                Invoke-UiDocker build --tag $build.Image --file (Join-Path $PSScriptRoot 'PrebuiltWeb.Dockerfile') `
                    --build-context "localconfig=$(Join-Path $FrontendPath 'deploy/local')" $BuiltFrontendPath
            } else {
                Invoke-UiCompose build $build.Service
            }
        }
        $state.frontend = $FrontendPath
        Write-UiJson $statePath $state
        Invoke-UiCompose up -d --no-build --pull never --wait --wait-timeout 180
        Initialize-UiAccount 'a' @('CatalogCurator', 'AiConfigurationAdmin', 'ConfirmReceiptDiscrepancy') $projectDirectory
        Initialize-UiAccount 'b' @() $projectDirectory
        Write-Output "Stack UI pronto su https://localhost:$($state.port) ($($state.project))."
        Write-Output "File di stato: $statePath"
    } finally { Restore-UiEnvironment $previous }
} finally { $lock.Dispose() }
