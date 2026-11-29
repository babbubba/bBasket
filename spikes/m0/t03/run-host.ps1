param([switch]$Device, [switch]$ShortExpiry)
$ErrorActionPreference = 'Stop'
$root = $PSScriptRoot
if ($Device) {
    $adb = Join-Path $root 'platform-tools\adb.exe'
    $rows = & $adb devices
    if ($LASTEXITCODE -ne 0) { throw 'ADB device query failed' }
    $entries = @($rows | Select-Object -Skip 1 | Where-Object { $_.Trim() })
    if ($entries.Count -ne 1 -or (($entries[0] -split '\s+')[1] -ne 'device')) {
        throw 'Connect one physical device and authorize USB debugging before starting the probe'
    }
}
$certRoot = Join-Path $root 'cert'
New-Item -Path $certRoot -ItemType Directory -Force | Out-Null
$env:T03_PASSWORD_A = if ($Device) { Read-Host 'Password account A (synthetic, mixed case, digit, symbol)' -MaskInput } else { 'PoC9!' + [guid]::NewGuid().ToString('N') }
$env:T03_PASSWORD_B = 'PoC9!' + [guid]::NewGuid().ToString('N')
$env:T03_ACCESS_SECONDS = if ($ShortExpiry) { if ($Device) { '20' } else { '3' } } else { '900' }
$env:ASPNETCORE_Kestrel__Certificates__Default__Password = [guid]::NewGuid().ToString('N')
$env:NODE_EXTRA_CA_CERTS = Join-Path $certRoot 'public-ca.pem'
$container = ('bbasket-m0-t03-host-probe-' + [guid]::NewGuid().ToString('N'))

$rsa = [System.Security.Cryptography.RSA]::Create(2048)
$sha = [System.Security.Cryptography.HashAlgorithmName]::SHA256
$padding = [System.Security.Cryptography.RSASignaturePadding]::Pkcs1
$caRequest = [System.Security.Cryptography.X509Certificates.CertificateRequest]::new('CN=T03 isolated CA', $rsa, $sha, $padding)
$caRequest.CertificateExtensions.Add([System.Security.Cryptography.X509Certificates.X509BasicConstraintsExtension]::new($true, $true, 0, $true))
$caRequest.CertificateExtensions.Add([System.Security.Cryptography.X509Certificates.X509KeyUsageExtension]::new([System.Security.Cryptography.X509Certificates.X509KeyUsageFlags]::KeyCertSign, $true))
$start = [DateTimeOffset]::UtcNow.AddMinutes(-5)
$end = $start.AddDays(1)
$ca = $caRequest.CreateSelfSigned($start, $end)
[IO.File]::WriteAllText($env:NODE_EXTRA_CA_CERTS, $ca.ExportCertificatePem())
$serverKey = [System.Security.Cryptography.RSA]::Create(2048)
$leafRequest = [System.Security.Cryptography.X509Certificates.CertificateRequest]::new('CN=T03 localhost', $serverKey, $sha, $padding)
$names = [System.Security.Cryptography.X509Certificates.SubjectAlternativeNameBuilder]::new()
$names.AddDnsName('localhost')
$names.AddIpAddress([System.Net.IPAddress]::Loopback)
$leafRequest.CertificateExtensions.Add($names.Build())
$usage = [System.Security.Cryptography.OidCollection]::new()
$usage.Add([System.Security.Cryptography.Oid]::new('1.3.6.1.5.5.7.3.1')) | Out-Null
$leafRequest.CertificateExtensions.Add([System.Security.Cryptography.X509Certificates.X509EnhancedKeyUsageExtension]::new($usage, $true))
$leaf = $leafRequest.Create($ca, $start, $end, [guid]::NewGuid().ToByteArray())
$certificate = [System.Security.Cryptography.X509Certificates.RSACertificateExtensions]::CopyWithPrivateKey($leaf, $serverKey)
$pfx = $certificate.Export([System.Security.Cryptography.X509Certificates.X509ContentType]::Pkcs12, $env:ASPNETCORE_Kestrel__Certificates__Default__Password)
[IO.File]::WriteAllBytes((Join-Path $certRoot 'server.pfx'), $pfx)

$published = Join-Path $root 'published'
try {
    docker run --rm -d --name $container -p '127.0.0.1:5443:8443' --mount "type=bind,source=$published,target=/app,readonly" --mount "type=bind,source=$certRoot,target=/cert,readonly" -e T03_PASSWORD_A -e T03_PASSWORD_B -e T03_ACCESS_SECONDS -e ASPNETCORE_Kestrel__Certificates__Default__Password -e ASPNETCORE_URLS=https://+:8443 -e ASPNETCORE_Kestrel__Certificates__Default__Path=/cert/server.pfx -w /app mcr.microsoft.com/dotnet/aspnet:10.0 dotnet identity.dll | Out-Null
    if ($LASTEXITCODE) { exit $LASTEXITCODE }
    $ready = $false
    for ($attempt = 0; $attempt -lt 25 -and -not $ready; $attempt++) {
        Start-Sleep -Milliseconds 350
        $null = node (Join-Path $root 'check-host.mjs') 2>$null
        $ready = $LASTEXITCODE -eq 0
    }
    if (-not $ready) { throw 'Kestrel HTTPS startup check did not pass' }
    if ($Device) {
        & (Join-Path $root 'build-android.ps1')
        if ($LASTEXITCODE) { exit $LASTEXITCODE }
        & (Join-Path $root 'platform-tools\adb.exe') reverse tcp:5443 tcp:5443
        if ($LASTEXITCODE) { exit $LASTEXITCODE }
        $reverseConfigured = $true
        & (Join-Path $root 'platform-tools\adb.exe') install -r (Join-Path $root 'mobile\android\app\build\outputs\apk\debug\app-debug.apk')
        if ($LASTEXITCODE) { exit $LASTEXITCODE }
        Read-Host 'Run the device checklist, then press Enter to stop the temporary service' | Out-Null
    } else {
        $caFile = $env:NODE_EXTRA_CA_CERTS
        Remove-Item Env:NODE_EXTRA_CA_CERTS
        $unexpectedTrust = node (Join-Path $root 'check-host.mjs') 2>&1
        if ($LASTEXITCODE -ne 1 -or $unexpectedTrust -notmatch 'UNABLE_TO_VERIFY_LEAF_SIGNATURE') { throw 'Expected unknown CA failure' }
        $env:NODE_EXTRA_CA_CERTS = $caFile
        Write-Output 'TLS-NEGATIVE PASS verification rejected untrusted root'
        $probe = if ($ShortExpiry) { 'expiry-host.mjs' } else { 'host-test.mjs' }
        node (Join-Path $root $probe)
        exit $LASTEXITCODE
    }
} finally {
    if ($reverseConfigured) { & (Join-Path $root 'platform-tools\adb.exe') reverse --remove tcp:5443 2>$null | Out-Null }
    docker rm -f $container 2>$null | Out-Null
    Remove-Item Env:T03_PASSWORD_A, Env:T03_PASSWORD_B, Env:T03_ACCESS_SECONDS, Env:ASPNETCORE_Kestrel__Certificates__Default__Password, Env:NODE_EXTRA_CA_CERTS -ErrorAction SilentlyContinue
}
