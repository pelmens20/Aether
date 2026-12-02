[CmdletBinding(SupportsShouldProcess=$true, ConfirmImpact='High')]
param([switch]$RemoveUserData)
Set-StrictMode -Version Latest
$ErrorActionPreference = 'Stop'
$installDir = Join-Path $env:LOCALAPPDATA 'Programs\Aether'
$dataDir = Join-Path $env:LOCALAPPDATA 'Aether'
try {
    if (Get-Process -Name Aether -ErrorAction SilentlyContinue) { throw 'Close Aether before uninstalling it.' }
    if ((Test-Path -LiteralPath $installDir) -and $PSCmdlet.ShouldProcess($installDir, 'Remove Aether application files')) { Remove-Item -LiteralPath $installDir -Recurse -Force }
    $desktopLink = Join-Path ([Environment]::GetFolderPath('DesktopDirectory')) 'Aether.lnk'
    $startMenuLink = Join-Path ([Environment]::GetFolderPath('Programs')) 'Aether'
    foreach ($path in @($desktopLink, $startMenuLink)) {
        if ((Test-Path -LiteralPath $path) -and $PSCmdlet.ShouldProcess($path, 'Remove Aether shortcut')) { Remove-Item -LiteralPath $path -Recurse -Force }
    }
    if ($RemoveUserData -and (Test-Path -LiteralPath $dataDir)) {
        Write-Warning "This permanently removes settings, game library, logs, backups and custom theme overrides: $dataDir"
        $confirmation = Read-Host 'Type DELETE AETHER DATA to continue'
        if ($confirmation -ceq 'DELETE AETHER DATA' -and $PSCmdlet.ShouldProcess($dataDir, 'Permanently remove Aether user data')) { Remove-Item -LiteralPath $dataDir -Recurse -Force }
        else { Write-Host 'User data was kept.' -ForegroundColor Yellow }
    }
    else { Write-Host 'User data was kept in %LOCALAPPDATA%\Aether.' -ForegroundColor Green }
    Write-Host 'Aether uninstall operation completed.' -ForegroundColor Green
}
catch { Write-Host "Uninstall failed: $($_.Exception.Message)" -ForegroundColor Red; exit 1 }
