<#
.SYNOPSIS
  OR08 live smoke of the five AI specialists on SYNTHETIC inputs, with hard call/spend caps. It makes PAID OpenRouter calls.
.DESCRIPTION
  Runs against an isolated stack that is already configured with the OpenRouter provider (see Start-LiveStack.ps1). The OpenRouter key
  stays in the stack's secret store: this script never reads, accepts or prints it. Refuses to start without -ConfirmSpend, without
  -MaxCalls/-MaxSpendUsd, with a non-local origin (unless -AllowRemoteOrigin), or with an output folder inside the repository.
  The run aborts as soon as a cap is reached; the caps are checked before and after every billable step (a document is the
  smallest step, so a single document can still use its own few calls: the per-job call budget of the server bounds it).
.PARAMETER Assign
  One entry per specialist, "Specialist=Provider:model", for all five specialists. Providers: OpenRouter (slug vendor/model[:variant])
  or Sparky (server alias). At least one must be OpenRouter. Mixed example:
    -Assign ReceiptTranscriber=Sparky:lfm,ReceiptExtractor=OpenRouter:vendor/model,ProductResolver=OpenRouter:vendor/model,
            MerchandiseClassifier=OpenRouter:vendor/model,NutritionExtractor=OpenRouter:vendor/vision-model
.EXAMPLE
  $env:NODE_EXTRA_CA_CERTS = '<secrets>/tls-root.pem'
  ./tests/smoke/live-openrouter/Invoke-LiveOpenRouter.ps1 -Origin https://localhost:58462 -AccountFile <secrets>/live.json `
    -Assign ReceiptTranscriber=OpenRouter:vendor/vision,ReceiptExtractor=OpenRouter:vendor/text,ProductResolver=OpenRouter:vendor/text,`
            MerchandiseClassifier=OpenRouter:vendor/text,NutritionExtractor=OpenRouter:vendor/vision `
    -MaxCalls 20 -MaxSpendUsd 0.50 -ConfirmSpend -NutritionProductId <guid>
#>
[CmdletBinding()]
param(
    [Parameter(Mandatory)][string]$Origin,
    [Parameter(Mandatory)][string]$AccountFile,
    [Parameter(Mandatory)][string[]]$Assign,
    [Parameter(Mandatory)][ValidateRange(1, 200)][int]$MaxCalls,
    [Parameter(Mandatory)][ValidateRange(0.0001, 20)][decimal]$MaxSpendUsd,
    [switch]$ConfirmSpend,
    [string]$OutDir,
    [switch]$SkipProbe,
    [ValidateRange(1, 3)][int]$ReceiptRuns = 1,
    [ValidateRange(1, 20)][int]$CallsPerReceiptEstimate = 6,
    [string]$NutritionProductId,
    [string]$NutritionProposalId,
    [switch]$AllowRemoteOrigin,
    [switch]$AllowUsedStack
)
$ErrorActionPreference = 'Stop'

if (-not $ConfirmSpend) {
    throw 'Refusing to start: this run makes PAID OpenRouter calls. Re-run with -ConfirmSpend only after the owner authorized the spend, the models and the caps.'
}
foreach ($value in @($Origin, $AccountFile, $OutDir, $NutritionProductId, $NutritionProposalId) + $Assign) {
    if ($value -match 'sk-or-|Bearer\s') { throw 'A parameter looks like an API key. The key stays in the stack secret store and is never passed to this script.' }
}
$uri = [Uri]$Origin
if ($uri.Scheme -ne 'https') { throw 'The origin must be https.' }
if (-not $AllowRemoteOrigin -and $uri.Host -notin @('localhost', '127.0.0.1', '::1') -and -not $uri.Host.EndsWith('.localhost') -and -not $uri.Host.EndsWith('.test')) {
    throw 'The origin is not local: the live smoke must run against an isolated stack. Use -AllowRemoteOrigin only for a dedicated private test host.'
}
foreach ($id in @($NutritionProductId, $NutritionProposalId)) {
    $parsed = [Guid]::Empty
    if ($id -and -not [Guid]::TryParse($id, [ref]$parsed)) { throw 'Nutrition target ids must be GUIDs.' }
}
if ($NutritionProductId -and $NutritionProposalId) { throw 'Give either -NutritionProductId or -NutritionProposalId.' }

$specialists = 'ReceiptTranscriber', 'ReceiptExtractor', 'ProductResolver', 'MerchandiseClassifier', 'NutritionExtractor'
$assignments = [ordered]@{}
foreach ($entry in ($Assign | ForEach-Object { $_ -split ',(?=[A-Za-z]+=)' })) {
    if ($entry -notmatch '^(?<s>[A-Za-z]+)=(?<p>OpenRouter|Sparky):(?<m>[A-Za-z0-9][A-Za-z0-9._/:-]{0,255})$') { throw "Invalid assignment '$entry' (expected Specialist=Provider:model)." }
    if ($specialists -notcontains $Matches.s) { throw "Unknown specialist '$($Matches.s)'." }
    if ($assignments.Contains($Matches.s)) { throw "Specialist '$($Matches.s)' assigned twice." }
    $assignments[$Matches.s] = @{ provider = $Matches.p; model = $Matches.m }
}
$missing = $specialists | Where-Object { -not $assignments.Contains($_) }
if ($missing) { throw "Missing assignment for: $($missing -join ', '). All five specialists must be assigned explicitly." }
$cloud = @($assignments.Values | Where-Object { $_.provider -eq 'OpenRouter' }).Count
if ($cloud -eq 0) { throw 'No specialist is assigned to OpenRouter: nothing to measure (and nothing to pay).' }
$label = if ($cloud -eq 5) { 'all-cloud' } else { "mixed-$cloud-of-5-cloud" }

$repository = (Resolve-Path (Join-Path $PSScriptRoot '../../..')).Path
if (-not $OutDir) { $OutDir = Join-Path ([IO.Path]::GetTempPath()) ("bbasket-or08-live-{0:yyyyMMdd-HHmmss}" -f (Get-Date)) }
New-Item -ItemType Directory -Force -Path $OutDir | Out-Null
$OutDir = (Resolve-Path $OutDir).Path
if ($OutDir.StartsWith($repository, [StringComparison]::OrdinalIgnoreCase)) { throw 'Write the report outside the repository (it is private run evidence, never committed).' }
$account = (Resolve-Path $AccountFile).Path
if ($account.StartsWith($repository, [StringComparison]::OrdinalIgnoreCase)) { throw 'The account file must live outside the repository.' }

$config = [ordered]@{
    origin = $Origin; accountFile = $account; outDir = $OutDir; assignments = $assignments
    maxCalls = $MaxCalls; maxSpendUsd = [double]$MaxSpendUsd; runProbe = (-not $SkipProbe); receiptRuns = $ReceiptRuns
    callsPerReceipt = $CallsPerReceiptEstimate; label = $label; allowUsedStack = [bool]$AllowUsedStack
    nutritionTarget = if ($NutritionProductId) { @{ productId = $NutritionProductId } } elseif ($NutritionProposalId) { @{ proposalId = $NutritionProposalId } } else { $null }
}
$configFile = Join-Path $OutDir 'run-config.json'
$config | ConvertTo-Json -Depth 6 | Set-Content -LiteralPath $configFile -Encoding utf8

Write-Output "OR08 live smoke ($label): at most $MaxCalls calls and $MaxSpendUsd USD, output $OutDir"
node (Join-Path $PSScriptRoot 'live-openrouter.mjs') $configFile
$code = $LASTEXITCODE
Write-Output "Report: $(Join-Path $OutDir 'report.md')"
exit $code
