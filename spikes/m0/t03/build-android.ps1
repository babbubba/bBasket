$ErrorActionPreference = 'Stop'
$spike = $PSScriptRoot
$env:JAVA_HOME = (Get-ChildItem -LiteralPath (Join-Path $spike 'jdk') -Directory | Select-Object -First 1).FullName
$env:ANDROID_HOME = Join-Path $spike 'sdk'
$env:ANDROID_USER_HOME = Join-Path $spike 'android-user'
$env:GRADLE_USER_HOME = Join-Path $spike 'gradle-user'
$env:PATH = (Join-Path $env:JAVA_HOME 'bin') + ';' + $env:PATH
$mobile = Join-Path $spike 'mobile'
$android = Join-Path $mobile 'android'
$debug = Join-Path $android 'app\src\debug'
New-Item -ItemType Directory -Force -Path (Join-Path $debug 'res\raw'), (Join-Path $debug 'res\xml') | Out-Null
Copy-Item -LiteralPath (Join-Path $spike 'cert\public-ca.pem') -Destination (Join-Path $debug 'res\raw\t03_ca.pem')
Copy-Item -LiteralPath (Join-Path $spike 'debug-manifest.xml') -Destination (Join-Path $debug 'AndroidManifest.xml')
Copy-Item -LiteralPath (Join-Path $spike 'network-security.xml') -Destination (Join-Path $debug 'res\xml\t03_network_security.xml')
Push-Location -LiteralPath $mobile
try {
    npm run build
    if ($LASTEXITCODE) { exit $LASTEXITCODE }
    npx --no-install cap sync android
    if ($LASTEXITCODE) { exit $LASTEXITCODE }
    Push-Location -LiteralPath $android
    try {
        & (Join-Path $android 'gradlew.bat') --no-daemon --console=plain assembleDebug
        if ($LASTEXITCODE) { exit $LASTEXITCODE }
        $apk = Join-Path $android 'app\build\outputs\apk\debug\app-debug.apk'
        $signer = Join-Path $env:ANDROID_HOME 'build-tools\36.0.0\apksigner.bat'
        & $signer verify --verbose $apk
        if ($LASTEXITCODE) { exit $LASTEXITCODE }
        Get-FileHash -Algorithm SHA256 -LiteralPath $apk | ForEach-Object { 'APK_SHA256=' + $_.Hash }
    } finally {
        Pop-Location
    }
} finally {
    Pop-Location
}
