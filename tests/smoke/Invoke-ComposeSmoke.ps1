param([switch]$SkipBuild, [int]$Port = 58443)

$ErrorActionPreference = 'Stop'
$repository = (Resolve-Path (Join-Path $PSScriptRoot '../..')).Path
$workspace = [IO.Directory]::CreateTempSubdirectory('bbasket-t11-smoke-')
$privateDirectory = Join-Path $workspace.FullName 'secrets'
$project = 'bbasket-t11-' + [guid]::NewGuid().ToString('N').Substring(0, 8)
$previous = @{}
$settings = @{
    COMPOSE_FILE = 'compose.yaml' + [IO.Path]::PathSeparator + 'tests/smoke/compose.fake.yaml'
    COMPOSE_PATH_SEPARATOR = [string][IO.Path]::PathSeparator
    BBASKET_PRIVATE_DIR = $privateDirectory
    BBASKET_HTTPS_PORT = [string]$Port
    BBASKET_EDGE_SUBNET = '172.30.243.0/24'
    BBASKET_PROXY_IP = '172.30.243.10'
    NODE_EXTRA_CA_CERTS = (Join-Path $privateDirectory 'tls-root.pem')
}

function Invoke-Compose {
    docker compose --project-name $project @args
    if ($LASTEXITCODE -ne 0) { throw 'Docker Compose smoke command failed.' }
}

function New-TestAccount([string]$Name) {
    $record = @{
        email = "$Name@t11-smoke.invalid"
        password = 'Qz8!' + [Convert]::ToHexString([Security.Cryptography.RandomNumberGenerator]::GetBytes(20))
        workspaceId = [guid]::NewGuid().ToString()
        workspaceName = "Synthetic workspace $Name"
    }
    $file = Join-Path $privateDirectory "$Name.json"
    [IO.File]::WriteAllText($file, ($record | ConvertTo-Json -Compress))
    return $file
}

Push-Location -LiteralPath $repository
try {
    foreach ($name in $settings.Keys) {
        $previous[$name] = [Environment]::GetEnvironmentVariable($name)
        [Environment]::SetEnvironmentVariable($name, $settings[$name])
    }
    & ./deploy/local/Initialize-LocalDev.ps1 -PrivateDirectory $privateDirectory
    $a = New-TestAccount 'a'
    $b = New-TestAccount 'b'

    Invoke-Compose config --quiet
    if (!$SkipBuild) { Invoke-Compose build }
    Invoke-Compose up -d --no-build --wait --wait-timeout 120
    foreach ($file in @($a, $b)) {
        Invoke-Compose run --rm --no-deps -v "${file}:/run/account.json:ro" api --provision-account /run/account.json
    }

    $migrations = Invoke-Compose exec -T postgres psql --username basket_migrator --dbname basket --tuples-only --no-align `
        --command 'select count(*) from public.__ef_migrations_history'
    $ddlAllowed = Invoke-Compose exec -T postgres psql --username basket_migrator --dbname basket --tuples-only --no-align `
        --command "select has_schema_privilege('basket_runtime', 'processing', 'CREATE')"
    if ([int]$migrations -lt 3 -or $ddlAllowed -ne 'f') { throw 'Migration history or runtime-role permissions are invalid.' }

    Write-Output 'PASS EF history and runtime-role DDL denied.'
    node tests/smoke/compose-http.mjs "https://localhost:${Port}" $a $b $project
    if ($LASTEXITCODE -ne 0) { throw 'HTTPS smoke failed.' }
} finally {
    try {
        Invoke-Compose down --volumes --remove-orphans
    } finally {
        foreach ($name in $previous.Keys) { [Environment]::SetEnvironmentVariable($name, $previous[$name]) }
        Pop-Location
        if ($workspace.Name -like 'bbasket-t11-smoke-*') { $workspace.Delete($true) }
    }
}
