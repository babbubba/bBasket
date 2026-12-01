param([switch]$RemoveVolumes)

$ErrorActionPreference = 'Stop'
$PSNativeCommandUseErrorActionPreference = $false
. (Join-Path $PSScriptRoot 'UiStack.ps1')
$lock = Lock-UiStack
try {
    $state = Read-UiState
    if (-not $state) { Write-Output 'Nessuno stack UI da fermare in questo worktree.'; return }
    Assert-LocalUiDocker

    $previous = Set-UiEnvironment $state $state.frontend
    try {
        $options = @('--remove-orphans')
        if ($RemoveVolumes) { $options += '--volumes' }
        Invoke-UiCompose down @options
        if ($RemoveVolumes) {
            $projectDirectory = Join-Path $stackDirectory $state.project
            [IO.Directory]::CreateDirectory($projectDirectory) | Out-Null
            [IO.File]::Move($statePath, (Join-Path $projectDirectory 'retired-stack.json'))
        }
    } finally { Restore-UiEnvironment $previous }
} finally { $lock.Dispose() }
