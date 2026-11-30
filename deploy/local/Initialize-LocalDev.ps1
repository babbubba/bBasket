param(
    [string]$PrivateDirectory = (Join-Path $PSScriptRoot '../../.local-dev'),
    [System.Net.IPAddress[]]$TlsIpAddress = @()
)

$ErrorActionPreference = 'Stop'
# Resolve relative paths against the current PowerShell location.
$target = $ExecutionContext.SessionState.Path.GetUnresolvedProviderPathFromPSPath($PrivateDirectory)
if (Test-Path -LiteralPath $target) {
    throw 'Choose a new private directory. Existing keys and database passwords are left intact.'
}
if ($IsWindows) {
    New-Item -ItemType Directory -Path $target | Out-Null
} else {
    [IO.Directory]::CreateDirectory($target, [IO.UnixFileMode]::UserRead -bor
        [IO.UnixFileMode]::UserWrite -bor [IO.UnixFileMode]::UserExecute) | Out-Null
}

function New-Password {
    [Convert]::ToHexString([Security.Cryptography.RandomNumberGenerator]::GetBytes(24))
}

function Save-Text([string]$Name, [string]$Value) {
    [IO.File]::WriteAllText((Join-Path $target $Name), $Value)
}

$ownerPassword = New-Password
$runtimePassword = New-Password
$protectionPassword = New-Password
Save-Text 'postgres-password' $ownerPassword
Save-Text 'runtime-password' $runtimePassword
Save-Text 'migration-connection' "Host=postgres;Database=basket;Username=basket_migrator;Password=$ownerPassword"
Save-Text 'runtime-connection' "Host=postgres;Database=basket;Username=basket_runtime;Password=$runtimePassword"
Save-Text 'data-protection-password' $protectionPassword

$hash = [Security.Cryptography.HashAlgorithmName]::SHA256
$padding = [Security.Cryptography.RSASignaturePadding]::Pkcs1
$start = [DateTimeOffset]::UtcNow.AddMinutes(-5)
$rootExpiry = $start.AddDays(90)
$protectionExpiry = $start.AddYears(2)
$rootKey = [Security.Cryptography.RSA]::Create(2048)
$serverKey = [Security.Cryptography.RSA]::Create(2048)
$protectionKey = [Security.Cryptography.RSA]::Create(2048)
try {
    $rootRequest = [Security.Cryptography.X509Certificates.CertificateRequest]::new(
        'CN=bBasket Local Dev CA', $rootKey, $hash, $padding)
    $rootRequest.CertificateExtensions.Add(
        [Security.Cryptography.X509Certificates.X509BasicConstraintsExtension]::new($true, $true, 0, $true))
    $rootRequest.CertificateExtensions.Add(
        [Security.Cryptography.X509Certificates.X509KeyUsageExtension]::new(
            [Security.Cryptography.X509Certificates.X509KeyUsageFlags]::KeyCertSign, $true))
    $root = $rootRequest.CreateSelfSigned($start, $rootExpiry)

    $serverRequest = [Security.Cryptography.X509Certificates.CertificateRequest]::new(
        'CN=localhost', $serverKey, $hash, $padding)
    $names = [Security.Cryptography.X509Certificates.SubjectAlternativeNameBuilder]::new()
    $names.AddDnsName('localhost')
    foreach ($address in $TlsIpAddress) { $names.AddIpAddress($address) }
    $serverRequest.CertificateExtensions.Add($names.Build())
    $usage = [Security.Cryptography.OidCollection]::new()
    $usage.Add([Security.Cryptography.Oid]::new('1.3.6.1.5.5.7.3.1')) | Out-Null
    $serverRequest.CertificateExtensions.Add(
        [Security.Cryptography.X509Certificates.X509EnhancedKeyUsageExtension]::new($usage, $true))
    $leaf = $serverRequest.Create($root, $start, $rootExpiry, [guid]::NewGuid().ToByteArray())
    Save-Text 'tls-root.pem' $root.ExportCertificatePem()
    Save-Text 'tls-certificate.pem' $leaf.ExportCertificatePem()
    Save-Text 'tls-private-key.pem' $serverKey.ExportPkcs8PrivateKeyPem()

    $protectionRequest = [Security.Cryptography.X509Certificates.CertificateRequest]::new(
        'CN=bBasket Local Data Protection', $protectionKey, $hash, $padding)
    $protection = $protectionRequest.CreateSelfSigned($start, $protectionExpiry)
    [IO.File]::WriteAllBytes(
        (Join-Path $target 'data-protection.pfx'),
        $protection.Export([Security.Cryptography.X509Certificates.X509ContentType]::Pkcs12, $protectionPassword))
} finally {
    if ($protection) { $protection.Dispose() }
    if ($leaf) { $leaf.Dispose() }
    if ($root) { $root.Dispose() }
    $protectionKey.Dispose()
    $serverKey.Dispose()
    $rootKey.Dispose()
}

Write-Output "Local secrets and certificates created in: $target"
Write-Output 'Trust only the public TLS root for this stack.'
