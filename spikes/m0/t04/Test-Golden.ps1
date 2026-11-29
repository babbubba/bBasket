param([Parameter(Mandatory)][string]$FixturePath)

$ErrorActionPreference = 'Stop'
$culture = [CultureInfo]::InvariantCulture
$manifest = Get-Content -LiteralPath $FixturePath -Raw | ConvertFrom-Json
$count = 0
foreach ($case in $manifest.cases) {
    $count++
    if ($case.expectedLineAmount) {
        $quantity = [decimal]::Parse($case.quantity, $culture)
        $unitPrice = [decimal]::Parse($case.unitPrice, $culture)
        $expectedLine = [decimal]::Parse($case.expectedLineAmount, $culture)
        $lineAmount = [Math]::Round($quantity * $unitPrice, 2, [MidpointRounding]::AwayFromZero)
        if ($lineAmount -ne $expectedLine) { throw "Line amount mismatch for $($case.id)" }
        if ($case.expectedNormalizedPerKg) {
            $kg = $quantity * [decimal]::Parse($case.verifiedFormatKgEach, $culture)
            $expectedNormalized = [decimal]::Parse($case.expectedNormalizedPerKg, $culture)
            if ([Math]::Round($lineAmount / $kg, 10, [MidpointRounding]::AwayFromZero) -ne $expectedNormalized) {
                throw "Normalized amount mismatch for $($case.id)"
            }
        }
    }
    if (-not $case.components) { continue }
    $counted = @{}
    $sources = [Collections.Generic.HashSet[int]]::new()
    $events = [Collections.Generic.HashSet[string]]::new()
    $duplicate = $false
    $hasUnknown = $false
    $due = [decimal]0
    foreach ($entry in $case.components) {
        if ($entry.source -lt 0 -or $entry.source -ge $case.fragments.Count) {
            throw "Invalid fixture source for $($case.id)"
        }
        if (-not $events.Add($entry.key)) { $duplicate = $true }
        switch ($entry.inclusion) {
            'Counted' {
                if (-not $sources.Add($entry.source)) { $duplicate = $true }
                $due += [decimal]::Parse($entry.amount, $culture)
                $counted[$entry.key] = $true
            }
            'Unknown' { $hasUnknown = $true }
        }
    }
    foreach ($entry in $case.components | Where-Object inclusion -eq 'IncludedInOther') {
        if (-not $counted.ContainsKey($entry.parent)) { throw "Missing counted parent for $($case.id)" }
    }
    $status = 'Reconciled'
    if ($duplicate) {
        $status = 'Invalid'
    } elseif ($hasUnknown -or $case.coverageComplete -eq $false -or $due -ne [decimal]::Parse($case.declaredDue, $culture)) {
        $status = 'NeedsReview'
    }
    if ($status -ne $case.expectedStatus) { throw "Status mismatch for $($case.id)" }
    if ($case.expectedDue -and $due -ne [decimal]::Parse($case.expectedDue, $culture)) {
        throw "Due mismatch for $($case.id)"
    }
    if ($case.expectedApplied) {
        $applied = [decimal]0
        foreach ($payment in $case.payments) {
            $amount = [decimal]::Parse($payment.applied, $culture)
            if ($payment.tendered -and ([decimal]::Parse($payment.tendered, $culture) - [decimal]::Parse($payment.change, $culture)) -ne $amount) {
                throw "Applied cash mismatch for $($case.id)"
            }
            $applied += $amount
        }
        if ($applied -ne [decimal]::Parse($case.expectedApplied, $culture)) { throw "Applied mismatch for $($case.id)" }
    }
}
Write-Output "Validated $count synthetic oracle cases"
