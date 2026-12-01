param([switch]$RemoveVolumes)
$ErrorActionPreference = 'Stop'
$repo = (Resolve-Path (Join-Path $PSScriptRoot '../../..')).Path
$state = Get-Content (Join-Path $env:LOCALAPPDATA 'bBasket\private\ui-redesign\stack\stack.json') -Raw | ConvertFrom-Json
if ($state.project -notlike 'bbasket-ui-*') { throw 'Project name inatteso.' }
$sep = [IO.Path]::PathSeparator
$env:COMPOSE_FILE = (@('compose.yaml', 'tests/smoke/compose.fake.yaml', 'tests/smoke/ui/compose.ui.yaml') -join $sep)
$env:COMPOSE_PATH_SEPARATOR = [string]$sep
$env:BBASKET_PRIVATE_DIR = Split-Path $state.accountA
$flags = @('--remove-orphans'); if ($RemoveVolumes) { $flags += '--volumes' }
Push-Location $repo
try { docker compose --project-name $state.project down @flags } finally { Pop-Location }
exit $LASTEXITCODE
