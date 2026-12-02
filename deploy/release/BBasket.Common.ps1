# Shared helpers for the bBasket release scripts. Dot-source from the scripts in this folder; do not run directly.
# Works with PowerShell 7 on Windows and Linux. Never deletes Docker volumes and never regenerates existing secrets.

Set-StrictMode -Version Latest
$script:BundleRoot = $PSScriptRoot
$script:Services = @('postgres', 'api', 'web')
$script:DataVolumes = @('receipt-storage', 'data-protection')

function Write-Step([string]$Message) { Write-Host "==> $Message" -ForegroundColor Cyan }

function Assert-Docker {
    if (-not (Get-Command docker -ErrorAction SilentlyContinue)) { throw 'Docker CLI not found. Install Docker Desktop or Docker Engine with the Compose plugin.' }
    $compose = (& docker compose version --short 2>$null)
    if ($LASTEXITCODE -ne 0 -or -not $compose) { throw 'The Docker Compose v2 plugin is required.' }
    if ([version]($compose.TrimStart('v') -replace '[^0-9.].*$', '') -lt [version]'2.24.0') {
        throw "Docker Compose 2.24 or newer is required (found $compose)."
    }
}

function Get-DefaultPrivateDirectory([string]$ProjectName) {
    if ($env:BBASKET_PRIVATE_DIR) { return $env:BBASKET_PRIVATE_DIR }
    $base = if ($IsWindows) { Join-Path $env:LOCALAPPDATA 'bBasket/private' } else { Join-Path $HOME '.local/share/bbasket/private' }
    return Join-Path $base $ProjectName
}

function ConvertTo-SlashPath([string]$Path) { return ([IO.Path]::GetFullPath($Path)) -replace '\\', '/' }

function Read-EnvFile([string]$Path) {
    $values = [ordered]@{}
    if (-not (Test-Path -LiteralPath $Path)) { return $values }
    foreach ($line in [IO.File]::ReadAllLines($Path)) {
        if ($line -match '^\s*#' -or $line -notmatch '^\s*([A-Za-z_][A-Za-z0-9_]*)=(.*)$') { continue }
        $values[$Matches[1]] = $Matches[2].Trim().Trim('"')
    }
    return $values
}

function Set-EnvValues([string]$Path, [hashtable]$Updates) {
    $current = Read-EnvFile $Path
    foreach ($key in $Updates.Keys) { $current[$key] = [string]$Updates[$key] }
    $lines = @('# bBasket deployment settings (no secrets). Written by Install-BBasket.ps1; safe to edit.')
    foreach ($key in $current.Keys) {
        $value = $current[$key]
        $lines += if ($value -match '\s') { "$key=`"$value`"" } else { "$key=$value" }
    }
    [IO.File]::WriteAllText($Path, ($lines -join "`n") + "`n")
}

function Get-BBasketContext {
    param([string]$PrivateDirectory, [string]$ProjectName)
    $resolvedName = if ($ProjectName) { $ProjectName } else { 'bbasket' }
    if (-not $PrivateDirectory) { $PrivateDirectory = Get-DefaultPrivateDirectory $resolvedName }
    $private = [IO.Path]::GetFullPath($ExecutionContext.SessionState.Path.GetUnresolvedProviderPathFromPSPath($PrivateDirectory))
    $envFile = Join-Path $private 'bbasket.env'
    $values = Read-EnvFile $envFile
    if (-not $ProjectName -and $values.Contains('BBASKET_PROJECT_NAME')) { $resolvedName = $values['BBASKET_PROJECT_NAME'] }
    $files = @((Join-Path $script:BundleRoot 'compose.yaml'))
    if ($values.Contains('BBASKET_PROFILE') -and $values['BBASKET_PROFILE'] -eq 'Vps') { $files += Join-Path $script:BundleRoot 'vps.compose.yaml' }
    if ($values.Contains('BBASKET_COMPOSE_OVERRIDES') -and $values['BBASKET_COMPOSE_OVERRIDES']) {
        $files += $values['BBASKET_COMPOSE_OVERRIDES'].Split('|', [StringSplitOptions]::RemoveEmptyEntries)
    }
    $ctx = [pscustomobject]@{
        Project = $resolvedName; Private = $private; EnvFile = $envFile; Values = $values; Files = $files
        VersionFile = Join-Path $private 'installed-version'
    }
    return $ctx
}

function Get-InstalledContext([string]$PrivateDirectory, [string]$ProjectName) {
    Assert-Docker
    $context = Get-BBasketContext -PrivateDirectory $PrivateDirectory -ProjectName $ProjectName
    if (-not (Test-Path -LiteralPath $context.EnvFile)) {
        throw "No installation found: '$($context.EnvFile)' is missing. Pass -PrivateDirectory (and -ProjectName) or run Install-BBasket.ps1."
    }
    # Installs made before the OpenRouter epic have no OpenRouter secret file; Compose needs it to exist. An empty file
    # keeps OpenRouter disabled, so upgrades and restarts work without reinstalling.
    if (-not $env:BBASKET_OPENROUTER_KEY_FILE -and -not (Test-Path -LiteralPath (Join-Path $context.Private 'openrouter-api-key'))) {
        Save-PrivateText $context.Private 'openrouter-api-key' ''
    }
    return $context
}

function Initialize-ComposeEnvironment($Context) {
    # Process variables beat --env-file in Compose, so the file's values are exported to keep the run deterministic.
    foreach ($key in $Context.Values.Keys) { [Environment]::SetEnvironmentVariable($key, [string]$Context.Values[$key]) }
    [Environment]::SetEnvironmentVariable('BBASKET_PRIVATE_DIR', (ConvertTo-SlashPath $Context.Private))
    [Environment]::SetEnvironmentVariable('BBASKET_PROJECT_NAME', $Context.Project)
}

function Get-ComposeArguments($Context) {
    $arguments = @('compose', '--project-name', $Context.Project, '--project-directory', $script:BundleRoot)
    if (Test-Path -LiteralPath $Context.EnvFile) { $arguments += @('--env-file', $Context.EnvFile) }
    foreach ($file in $Context.Files) { $arguments += @('-f', $file) }
    return $arguments
}

function Invoke-Compose($Context, [string[]]$Arguments, [switch]$IgnoreExitCode) {
    Initialize-ComposeEnvironment $Context
    & docker @(Get-ComposeArguments $Context) @Arguments | Out-Host
    if (-not $IgnoreExitCode -and $LASTEXITCODE -ne 0) {
        throw "docker compose $($Arguments -join ' ') failed with exit code $LASTEXITCODE."
    }
}

function Get-InstalledVersion($Context) {
    if (Test-Path -LiteralPath $Context.VersionFile) { return ([IO.File]::ReadAllText($Context.VersionFile)).Trim() }
    return $null
}

function Set-InstalledVersion($Context, [string]$Version) {
    $previous = Get-InstalledVersion $Context
    [IO.File]::WriteAllText($Context.VersionFile, "$Version`n")
    $stamp = [DateTime]::UtcNow.ToString('o')
    [IO.File]::AppendAllText((Join-Path $Context.Private 'version-history.log'), "$stamp installed=$Version previous=$previous`n")
}

function Get-ComposeImage($Context, [string]$Service) {
    Initialize-ComposeEnvironment $Context
    $json = & docker @(Get-ComposeArguments $Context) config --format json
    if ($LASTEXITCODE -ne 0) { throw 'docker compose config failed.' }
    return ($json | ConvertFrom-Json).services.$Service.image
}

function Get-RunningServices($Context) {
    Initialize-ComposeEnvironment $Context
    $names = & docker @(Get-ComposeArguments $Context) ps --status running --services 2>$null
    if ($LASTEXITCODE -ne 0) { return @() }
    return @($names | Where-Object { $_ })
}

function Get-ProjectVolume($Context, [string]$Name) {
    $found = & docker volume ls --quiet --filter "label=com.docker.compose.project=$($Context.Project)" --filter "label=com.docker.compose.volume=$Name"
    $found = @($found | Where-Object { $_ })
    if ($found.Count -ne 1) { throw "Docker volume '$Name' of project '$($Context.Project)' was not found (found $($found.Count))." }
    return $found[0]
}

# ---- Readiness and smoke -------------------------------------------------------------------------------------------

function Get-HttpStatus($Context, [string]$Path) {
    Initialize-ComposeEnvironment $Context
    $code = & docker @(Get-ComposeArguments $Context) exec -T web curl --silent --output /dev/null --write-out '%{http_code}' `
        --max-time 10 --cacert /run/secrets/tls_root_certificate "https://localhost:8443$Path" 2>$null
    if ($LASTEXITCODE -ne 0) { return 0 }
    return [int]$code
}

function Test-BBasketSmoke($Context) {
    $result = [ordered]@{}
    foreach ($path in '/accedi', '/api/v1/ready') { $result[$path] = Get-HttpStatus $Context $path }
    return $result
}

function Wait-BBasketReady($Context, [int]$TimeoutSeconds = 180) {
    $deadline = [DateTime]::UtcNow.AddSeconds($TimeoutSeconds)
    do {
        $smoke = Test-BBasketSmoke $Context
        if (@($smoke.Values | Where-Object { $_ -ne 200 }).Count -eq 0) { return $smoke }
        Start-Sleep -Seconds 3
    } while ([DateTime]::UtcNow -lt $deadline)
    throw "bBasket did not become ready within $TimeoutSeconds s (login page $($smoke['/accedi']), ready $($smoke['/api/v1/ready']))."
}

# ---- Secrets and certificates ----------------------------------------------------------------------------------------

function New-RandomHex { [Convert]::ToHexString([Security.Cryptography.RandomNumberGenerator]::GetBytes(24)) }

function Save-PrivateText([string]$Directory, [string]$Name, [string]$Value) {
    $path = Join-Path $Directory $Name
    [IO.File]::WriteAllText($path, $Value)
    if (-not $IsWindows) { [IO.File]::SetUnixFileMode($path, [IO.UnixFileMode]::UserRead -bor [IO.UnixFileMode]::UserWrite) }
}

function New-TlsLeafCertificate([string]$Directory, [string[]]$TlsNames, $RootCertificate) {
    $hash = [Security.Cryptography.HashAlgorithmName]::SHA256
    $padding = [Security.Cryptography.RSASignaturePadding]::Pkcs1
    $start = [DateTimeOffset]::UtcNow.AddMinutes(-5)
    $serverKey = [Security.Cryptography.RSA]::Create(2048)
    try {
        $request = [Security.Cryptography.X509Certificates.CertificateRequest]::new('CN=localhost', $serverKey, $hash, $padding)
        $names = [Security.Cryptography.X509Certificates.SubjectAlternativeNameBuilder]::new()
        $names.AddDnsName('localhost')
        foreach ($name in ($TlsNames | Where-Object { $_ } | Select-Object -Unique)) {
            $address = $null
            if ([Net.IPAddress]::TryParse($name, [ref]$address)) { $names.AddIpAddress($address) } elseif ($name -ne 'localhost') { $names.AddDnsName($name) }
        }
        $request.CertificateExtensions.Add($names.Build())
        $usage = [Security.Cryptography.OidCollection]::new()
        $usage.Add([Security.Cryptography.Oid]::new('1.3.6.1.5.5.7.3.1')) | Out-Null
        $request.CertificateExtensions.Add([Security.Cryptography.X509Certificates.X509EnhancedKeyUsageExtension]::new($usage, $true))
        # 397 days keeps the leaf inside the validity cap enforced by Chrome and Android.
        $leaf = $request.Create($RootCertificate, $start, $start.AddDays(397), [guid]::NewGuid().ToByteArray())
        Save-PrivateText $Directory 'tls-certificate.pem' $leaf.ExportCertificatePem()
        Save-PrivateText $Directory 'tls-private-key.pem' $serverKey.ExportPkcs8PrivateKeyPem()
        $leaf.Dispose()
    } finally { $serverKey.Dispose() }
}

function New-BBasketSecrets([string]$Directory, [string[]]$TlsNames, [int]$PoolSize) {
    if (Test-Path -LiteralPath $Directory) { throw "Refusing to create secrets in existing directory '$Directory'." }
    if ($IsWindows) { New-Item -ItemType Directory -Path $Directory | Out-Null }
    else {
        [IO.Directory]::CreateDirectory($Directory, [IO.UnixFileMode]::UserRead -bor [IO.UnixFileMode]::UserWrite -bor [IO.UnixFileMode]::UserExecute) | Out-Null
    }
    $pool = if ($PoolSize -gt 0) { ";Maximum Pool Size=$PoolSize" } else { '' }
    $owner = New-RandomHex; $runtime = New-RandomHex; $protection = New-RandomHex
    Save-PrivateText $Directory 'postgres-password' $owner
    Save-PrivateText $Directory 'runtime-password' $runtime
    Save-PrivateText $Directory 'migration-connection' "Host=postgres;Database=basket;Username=basket_migrator;Password=$owner"
    Save-PrivateText $Directory 'runtime-connection' "Host=postgres;Database=basket;Username=basket_runtime;Password=$runtime$pool"
    Save-PrivateText $Directory 'data-protection-password' $protection

    $hash = [Security.Cryptography.HashAlgorithmName]::SHA256
    $padding = [Security.Cryptography.RSASignaturePadding]::Pkcs1
    $start = [DateTimeOffset]::UtcNow.AddMinutes(-5)
    $rootKey = [Security.Cryptography.RSA]::Create(3072)
    $protectionKey = [Security.Cryptography.RSA]::Create(2048)
    try {
        $rootRequest = [Security.Cryptography.X509Certificates.CertificateRequest]::new('CN=bBasket Private CA', $rootKey, $hash, $padding)
        $rootRequest.CertificateExtensions.Add([Security.Cryptography.X509Certificates.X509BasicConstraintsExtension]::new($true, $true, 0, $true))
        $rootRequest.CertificateExtensions.Add([Security.Cryptography.X509Certificates.X509KeyUsageExtension]::new(
            [Security.Cryptography.X509Certificates.X509KeyUsageFlags]::KeyCertSign, $true))
        $root = $rootRequest.CreateSelfSigned($start, $start.AddYears(5))
        Save-PrivateText $Directory 'tls-root.pem' $root.ExportCertificatePem()
        # The CA key stays private so the server certificate can be renewed without re-trusting the CA on phones.
        Save-PrivateText $Directory 'tls-root-private-key.pem' $rootKey.ExportPkcs8PrivateKeyPem()
        New-TlsLeafCertificate $Directory $TlsNames $root

        $protectionRequest = [Security.Cryptography.X509Certificates.CertificateRequest]::new('CN=bBasket Data Protection', $protectionKey, $hash, $padding)
        $protectionCert = $protectionRequest.CreateSelfSigned($start, $start.AddYears(10))
        $pfx = Join-Path $Directory 'data-protection.pfx'
        [IO.File]::WriteAllBytes($pfx, $protectionCert.Export([Security.Cryptography.X509Certificates.X509ContentType]::Pkcs12, $protection))
        if (-not $IsWindows) { [IO.File]::SetUnixFileMode($pfx, [IO.UnixFileMode]::UserRead -bor [IO.UnixFileMode]::UserWrite) }
        $protectionCert.Dispose(); $root.Dispose()
    } finally { $protectionKey.Dispose(); $rootKey.Dispose() }
}

function Update-TlsLeaf([string]$Directory, [string[]]$TlsNames) {
    $rootPem = Join-Path $Directory 'tls-root.pem'; $keyPem = Join-Path $Directory 'tls-root-private-key.pem'
    if (-not (Test-Path -LiteralPath $keyPem)) { throw 'tls-root-private-key.pem is missing: this installation cannot renew the server certificate.' }
    $rootKey = [Security.Cryptography.RSA]::Create()
    $rootKey.ImportFromPem([IO.File]::ReadAllText($keyPem))
    $root = [Security.Cryptography.X509Certificates.X509Certificate2]::CreateFromPem([IO.File]::ReadAllText($rootPem))
    $signing = [Security.Cryptography.X509Certificates.RSACertificateExtensions]::CopyWithPrivateKey($root, $rootKey)
    try { New-TlsLeafCertificate $Directory $TlsNames $signing } finally { $signing.Dispose(); $root.Dispose(); $rootKey.Dispose() }
}

function Get-TlsExpiry([string]$Directory) {
    $path = Join-Path $Directory 'tls-certificate.pem'
    if (-not (Test-Path -LiteralPath $path)) { return $null }
    $certificate = [Security.Cryptography.X509Certificates.X509Certificate2]::CreateFromPem([IO.File]::ReadAllText($path))
    try { return $certificate.NotAfter.ToUniversalTime() } finally { $certificate.Dispose() }
}

function Set-DbPoolSize([string]$Directory, [int]$PoolSize) {
    foreach ($name in 'runtime-connection', 'migration-connection') {
        $path = Join-Path $Directory $name
        $text = ([IO.File]::ReadAllText($path)).Trim() -replace ';Maximum Pool Size=\d+', ''
        [IO.File]::WriteAllText($path, "$text;Maximum Pool Size=$PoolSize")
    }
}

# ---- Backup and restore ----------------------------------------------------------------------------------------------

function Get-Sha256([string]$Path) { (Get-FileHash -LiteralPath $Path -Algorithm SHA256).Hash.ToLowerInvariant() }

function Invoke-VolumeTar($Context, [string]$Mode, [string]$Volume, [string]$BackupDirectory, [string]$Archive, [string]$Image) {
    $backupMount = (ConvertTo-SlashPath $BackupDirectory) + ':/backup'
    if ($Mode -eq 'save') {
        & docker run --rm --entrypoint tar -v "${Volume}:/data:ro" -v $backupMount $Image czf "/backup/$Archive" --numeric-owner -C /data .
    } else {
        # Replace the volume CONTENT (the volume itself is kept) with the archived content.
        & docker run --rm --entrypoint sh -v "${Volume}:/data" -v "${backupMount}:ro" $Image -c `
            "find /data -mindepth 1 -delete && tar xzf /backup/$Archive --numeric-owner -p -C /data"
    }
    if ($LASTEXITCODE -ne 0) { throw "Volume archive step '$Mode' failed for $Volume." }
}

function Invoke-BBasketBackup {
    param($Context, [string]$BackupRoot, [switch]$KeepStopped)
    $version = (Get-InstalledVersion $Context)
    if (-not $version) { $version = $Context.Values['BBASKET_VERSION'] }
    $stamp = [DateTime]::UtcNow.ToString('yyyyMMdd-HHmmss')
    $directory = Join-Path $BackupRoot "$($Context.Project)-$stamp-v$version"
    if (Test-Path -LiteralPath $directory) { throw "Backup folder '$directory' already exists." }
    New-Item -ItemType Directory -Path $directory -Force | Out-Null
    $running = Get-RunningServices $Context
    $image = Get-ComposeImage $Context 'postgres'

    Write-Step 'Stopping web and api for a consistent copy (database and files at the same point in time)'
    Invoke-Compose $Context @('up', '-d', '--wait', '--wait-timeout', '150', 'postgres') | Out-Host
    Invoke-Compose $Context @('stop', 'web', 'api') -IgnoreExitCode | Out-Host
    try {
        Write-Step 'Dumping the database (pg_dump custom format)'
        Invoke-Compose $Context @('exec', '-T', 'postgres', 'pg_dump', '--username', 'basket_migrator', '--dbname', 'basket', '--create', '--format', 'custom', '--file', '/tmp/basket.dump')
        Invoke-Compose $Context @('cp', 'postgres:/tmp/basket.dump', (Join-Path $directory 'db.dump'))
        Invoke-Compose $Context @('exec', '-T', 'postgres', 'rm', '-f', '/tmp/basket.dump')
        $migrations = (& docker @(Get-ComposeArguments $Context) exec -T postgres psql --username basket_migrator --dbname basket --tuples-only --no-align `
            --command 'select count(*) from public.__ef_migrations_history').Trim()

        foreach ($name in $script:DataVolumes) {
            Write-Step "Archiving volume $name"
            Invoke-VolumeTar $Context 'save' (Get-ProjectVolume $Context $name) $directory "$name.tar.gz" $image
        }
        Write-Step 'Copying private configuration and secrets'
        $privateCopy = Join-Path $directory 'private'
        New-Item -ItemType Directory -Path $privateCopy | Out-Null
        Get-ChildItem -LiteralPath $Context.Private -File | Where-Object { $_.Name -notlike 'tmp-account-*' } |
            ForEach-Object { Copy-Item -LiteralPath $_.FullName -Destination $privateCopy }
    } finally {
        if (-not $KeepStopped -and $running.Count -gt 0) {
            Write-Step 'Restarting the application'
            Invoke-Compose $Context @('up', '-d', '--wait', '--wait-timeout', '150', '--pull', 'never') -IgnoreExitCode | Out-Host
        }
    }

    $files = Get-ChildItem -LiteralPath $directory -File -Recurse | ForEach-Object {
        [ordered]@{ path = [IO.Path]::GetRelativePath($directory, $_.FullName) -replace '\\', '/'; bytes = $_.Length; sha256 = Get-Sha256 $_.FullName }
    }
    $manifest = [ordered]@{
        schema = 1; createdUtc = [DateTime]::UtcNow.ToString('o'); project = $Context.Project; version = $version
        images = [ordered]@{ api = Get-ComposeImage $Context 'api'; web = Get-ComposeImage $Context 'web'; postgres = $image }
        efMigrationsApplied = [int]$migrations; appStoppedDuringCopy = $true; containsSecrets = $true; files = @($files)
    }
    [IO.File]::WriteAllText((Join-Path $directory 'manifest.json'), ($manifest | ConvertTo-Json -Depth 6))
    return $directory
}

function Test-BackupFolder([string]$Directory) {
    $manifestPath = Join-Path $Directory 'manifest.json'
    if (-not (Test-Path -LiteralPath $manifestPath)) { throw "No manifest.json in '$Directory'." }
    $manifest = [IO.File]::ReadAllText($manifestPath) | ConvertFrom-Json
    foreach ($file in $manifest.files) {
        $path = Join-Path $Directory $file.path
        if (-not (Test-Path -LiteralPath $path)) { throw "Backup file missing: $($file.path)" }
        if ((Get-Sha256 $path) -ne $file.sha256) { throw "Checksum mismatch: $($file.path)" }
    }
    return $manifest
}

function Invoke-BBasketRestoreData {
    # Replaces database and file volumes with the content of a verified backup, then starts the application.
    param($Context, [string]$BackupDirectory, $Manifest)
    $image = Get-ComposeImage $Context 'postgres'
    Write-Step 'Stopping web and api'
    Invoke-Compose $Context @('up', '-d', '--wait', '--wait-timeout', '150', 'postgres') | Out-Host
    Invoke-Compose $Context @('stop', 'web', 'api') -IgnoreExitCode | Out-Host
    Write-Step 'Restoring the database'
    Invoke-Compose $Context @('cp', (Join-Path $BackupDirectory 'db.dump'), 'postgres:/tmp/restore.dump')
    Invoke-Compose $Context @('exec', '-T', 'postgres', 'pg_restore', '--username', 'basket_migrator', '--dbname', 'postgres', '--create', '--clean', '--if-exists', '--exit-on-error', '/tmp/restore.dump')
    Invoke-Compose $Context @('exec', '-T', 'postgres', 'rm', '-f', '/tmp/restore.dump')
    foreach ($name in $script:DataVolumes) {
        Write-Step "Restoring volume $name"
        Invoke-VolumeTar $Context 'restore' (Get-ProjectVolume $Context $name) $BackupDirectory "$name.tar.gz" $image
    }
    Write-Step 'Starting the application'
    Invoke-Compose $Context @('up', '-d', '--wait', '--wait-timeout', '150', '--pull', 'never') | Out-Host
}
