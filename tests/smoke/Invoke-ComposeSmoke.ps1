param([switch]$SkipBuild, [int]$Port = 58443)

$ErrorActionPreference = 'Stop'
$repository = (Resolve-Path (Join-Path $PSScriptRoot '../..')).Path
$workspace = [IO.Directory]::CreateTempSubdirectory('bbasket-t11-smoke-')
$privateDirectory = Join-Path $workspace.FullName 'secrets'
$project = 'bbasket-t11-' + [guid]::NewGuid().ToString('N').Substring(0, 8)
$previous = @{}
$settings = @{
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

    $aRecord = Get-Content -LiteralPath $a -Raw | ConvertFrom-Json
    $receipt = [guid]::NewGuid().ToString()
    $draft = [guid]::NewGuid().ToString()
    $job = [guid]::NewGuid().ToString()
    Get-Content -LiteralPath tests/integration/database/t11-stub.sql -Raw |
        docker compose --project-name $project exec -T postgres psql --username basket_migrator --dbname basket `
            --set "workspace=$($aRecord.workspaceId)" --set "receipt=$receipt" --set "draft=$draft" --set "job=$job" --file -
    if ($LASTEXITCODE -ne 0) { throw 'Could not seed the durable stub fixture.' }
    node tests/smoke/compose-http.mjs "https://localhost:${Port}" $a $b $project
    if ($LASTEXITCODE -ne 0) { throw 'HTTPS smoke failed.' }

    $query = "select j.status, j.execution_generation, d.status, d.version from processing.jobs j join personal.receipt_drafts d on d.id = j.draft_id where j.id = '$job'"
    $result = $null
    for ($attempt = 0; $attempt -lt 15; $attempt++) {
        $result = Invoke-Compose exec -T postgres psql --username basket_migrator --dbname basket --tuples-only --no-align --command $query
        if ($result -eq 'Succeeded|1|NeedsReview|2') { break }
        Start-Sleep -Seconds 2
    }
    if ($result -ne 'Succeeded|1|NeedsReview|2') { throw "Unexpected durable stub result: $result" }
    Write-Output 'PASS EF history, runtime-role DDL denied, startup dispatch from PostgreSQL and one stub draft commit.'
} finally {
    try {
        Invoke-Compose down --volumes --remove-orphans
    } finally {
        foreach ($name in $previous.Keys) { [Environment]::SetEnvironmentVariable($name, $previous[$name]) }
        Pop-Location
        if ($workspace.Name -like 'bbasket-t11-smoke-*') { $workspace.Delete($true) }
    }
}
