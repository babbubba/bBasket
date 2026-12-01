<#
.SYNOPSIS
Provisions one account (creates only, never updates) with the capabilities AiConfigurationAdmin and CatalogCurator.

.DESCRIPTION
Either pass -AccountFile (a private JSON with email, password, workspaceId, workspaceName) or -Email and -WorkspaceName
(the password is asked interactively and never echoed). The script writes a temporary JSON into the private directory,
runs `api --provision-account` and always deletes the temporary file. Your own -AccountFile is not modified; use
-RemoveSource to delete it after success.
#>
[CmdletBinding()]
param(
    [string]$PrivateDirectory, [string]$ProjectName,
    [string]$AccountFile,
    [string]$Email,
    [string]$WorkspaceName,
    [string]$WorkspaceId,
    [ValidateSet('AiConfigurationAdmin', 'CatalogCurator', 'ConfirmReceiptDiscrepancy')]
    [string[]]$Capabilities = @('AiConfigurationAdmin', 'CatalogCurator'),
    [switch]$RemoveSource
)
$ErrorActionPreference = 'Stop'
. (Join-Path $PSScriptRoot 'BBasket.Common.ps1')
$Context = Get-InstalledContext $PrivateDirectory $ProjectName

if ($AccountFile) {
    $record = [IO.File]::ReadAllText((Resolve-Path -LiteralPath $AccountFile).Path) | ConvertFrom-Json -AsHashtable
} else {
    if (-not $Email -or -not $WorkspaceName) { throw 'Pass -AccountFile, or both -Email and -WorkspaceName.' }
    $secure = Read-Host -Prompt "Password for $Email" -AsSecureString
    $record = @{
        email = $Email; password = [Net.NetworkCredential]::new('', $secure).Password; workspaceName = $WorkspaceName
        workspaceId = if ($WorkspaceId) { $WorkspaceId } else { [guid]::NewGuid().ToString() }
    }
}
if (-not $record.ContainsKey('workspaceId')) { $record['workspaceId'] = [guid]::NewGuid().ToString() }
$existingCapabilities = if ($record.ContainsKey('capabilities')) { @($record['capabilities']) } else { @() }
$record['capabilities'] = @($existingCapabilities + $Capabilities | Select-Object -Unique)

$temporary = Join-Path $Context.Private ("tmp-account-{0}.json" -f [guid]::NewGuid().ToString('N'))
try {
    Save-PrivateText $Context.Private (Split-Path $temporary -Leaf) ($record | ConvertTo-Json -Compress)
    $mount = (ConvertTo-SlashPath $temporary) + ':/run/account.json:ro'
    Invoke-Compose $Context @('run', '--rm', '--no-deps', '-v', $mount, 'api', '--provision-account', '/run/account.json')
    Write-Host "Account provisioned with capabilities: $($record['capabilities'] -join ', ')." -ForegroundColor Green
    if ($AccountFile -and $RemoveSource) { Remove-Item -LiteralPath $AccountFile -Force }
    elseif ($AccountFile) { Write-Warning "Delete the source file when you no longer need it: $AccountFile" }
} finally {
    if (Test-Path -LiteralPath $temporary) { Remove-Item -LiteralPath $temporary -Force }
    $record = $null
}
