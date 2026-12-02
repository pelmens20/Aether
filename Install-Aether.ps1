[CmdletBinding()]
param(
    [switch]$NoDesktopShortcut,
    [switch]$NoStartMenuShortcut,
    [switch]$NoLaunch,
    [switch]$SkipSdkInstall
)
Set-StrictMode -Version Latest
$ErrorActionPreference = 'Stop'

function Write-Step([string]$Message) { Write-Host "`n[Aether] $Message" -ForegroundColor Cyan }
function Get-DotNetCommand {
    $cmd = Get-Command dotnet -ErrorAction SilentlyContinue
    if ($cmd) { return $cmd.Source }
    foreach ($candidate in @("$env:ProgramFiles\dotnet\dotnet.exe", "${env:ProgramFiles(x86)}\dotnet\dotnet.exe")) {
        if ($candidate -and (Test-Path -LiteralPath $candidate)) { return $candidate }
    }
    return $null
}
function New-AetherShortcut([string]$Path, [string]$Target, [string]$WorkingDirectory) {
    New-Item -ItemType Directory -Path (Split-Path -Parent $Path) -Force | Out-Null
    $shell = New-Object -ComObject WScript.Shell
    $shortcut = $shell.CreateShortcut($Path)
    $shortcut.TargetPath = $Target
    $shortcut.WorkingDirectory = $WorkingDirectory
    $shortcut.IconLocation = "$Target,0"
    $shortcut.Description = 'Aether — игровая оболочка Windows'
    $shortcut.Save()
}

try {
    if ($env:OS -ne 'Windows_NT') { throw 'Aether requires Windows 10 (19041+) or Windows 11.' }
    if (-not [Environment]::Is64BitOperatingSystem) { throw 'Aether release requires 64-bit Windows.' }
    if (Get-Process -Name Aether -ErrorAction SilentlyContinue) { throw 'Close Aether before installing or updating it.' }

    $repoRoot = $PSScriptRoot
    $readyExe = Join-Path $repoRoot 'Aether.exe'
    $sourceProject = Join-Path $repoRoot 'src\Aether\Aether.csproj'
    $installToken = [Guid]::NewGuid().ToString("N")
    $stage = Join-Path $env:LOCALAPPDATA "Programs\.Aether-stage-$installToken"
    $target = Join-Path $env:LOCALAPPDATA 'Programs\Aether'
    $backup = Join-Path $env:LOCALAPPDATA "Programs\.Aether-backup-$installToken"
    $publishSource = $null

    if (Test-Path -LiteralPath $readyExe -PathType Leaf) {
        Write-Step 'Using the ready-to-run release package.'
        $publishSource = $repoRoot
    }
    elseif (Test-Path -LiteralPath $sourceProject -PathType Leaf) {
        Write-Step 'Preparing a self-contained build from source.'
        $dotnet = Get-DotNetCommand
        if (-not $dotnet) {
            if ($SkipSdkInstall) { throw '.NET 8 SDK is missing. Install it from https://dotnet.microsoft.com/download/dotnet/8.0 and retry.' }
            $winget = Get-Command winget -ErrorAction SilentlyContinue
            if (-not $winget) { throw '.NET 8 SDK is missing and winget is unavailable. Install the SDK from https://dotnet.microsoft.com/download/dotnet/8.0.' }
            $answer = Read-Host '.NET 8 SDK is required to build from source. Install it now with winget? [y/N]'
            if ($answer -notin @('y','Y','yes','YES')) { throw 'Installation cancelled. Install .NET 8 SDK and rerun Install-Aether.ps1.' }
            & $winget.Source install --id Microsoft.DotNet.SDK.8 --exact --silent --accept-source-agreements --accept-package-agreements
            if ($LASTEXITCODE -ne 0) { throw "winget failed with exit code $LASTEXITCODE." }
            $dotnet = Get-DotNetCommand
            if (-not $dotnet) { throw 'The SDK was installed. Open a new PowerShell window and rerun this script.' }
        }
        $sdkList = & $dotnet --list-sdks
        if ($LASTEXITCODE -ne 0 -or -not ($sdkList | Where-Object { $_ -match '^8\.' })) { throw '.NET 8 SDK was not found. Install SDK 8.0.x and retry.' }
        if (Test-Path -LiteralPath $stage) { Remove-Item -LiteralPath $stage -Recurse -Force }
        New-Item -ItemType Directory -Path $stage -Force | Out-Null
        Push-Location $repoRoot
        try {
            & $dotnet restore $sourceProject --verbosity minimal
            if ($LASTEXITCODE -ne 0) { throw "dotnet restore failed with exit code $LASTEXITCODE." }
            & $dotnet publish $sourceProject --configuration Release --runtime win-x64 --self-contained true -p:PublishSingleFile=false -p:DebugType=None -p:DebugSymbols=false --output $stage
            if ($LASTEXITCODE -ne 0) { throw "dotnet publish failed with exit code $LASTEXITCODE." }
        }
        finally { Pop-Location }
        $publishSource = $stage
    }
    else { throw 'Aether.exe was not found and this folder is not a source checkout. Extract the complete release ZIP or run this script from the repository root.' }

    if (-not (Test-Path -LiteralPath (Join-Path $publishSource 'Aether.exe') -PathType Leaf)) { throw 'Package verification failed: Aether.exe is missing.' }
    Write-Step 'Installing for the current Windows user.'
    $parent = Split-Path -Parent $target
    New-Item -ItemType Directory -Path $parent -Force | Out-Null
    if (Test-Path -LiteralPath $target) { Move-Item -LiteralPath $target -Destination $backup }
    try {
        if ($publishSource -eq $stage) { Move-Item -LiteralPath $stage -Destination $target }
        else { New-Item -ItemType Directory -Path $target -Force | Out-Null; Copy-Item -Path (Join-Path $publishSource '*') -Destination $target -Recurse -Force }
        if (-not (Test-Path -LiteralPath (Join-Path $target 'Aether.exe'))) { throw 'Installed executable verification failed.' }
        if (Test-Path -LiteralPath $backup) { Remove-Item -LiteralPath $backup -Recurse -Force }
    }
    catch {
        if (Test-Path -LiteralPath $target) { Remove-Item -LiteralPath $target -Recurse -Force }
        if (Test-Path -LiteralPath $backup) { Move-Item -LiteralPath $backup -Destination $target }
        throw
    }
    finally { if (Test-Path -LiteralPath $stage) { Remove-Item -LiteralPath $stage -Recurse -Force -ErrorAction SilentlyContinue } }

    $exe = Join-Path $target 'Aether.exe'
    if (-not $NoDesktopShortcut) { New-AetherShortcut (Join-Path ([Environment]::GetFolderPath('DesktopDirectory')) 'Aether.lnk') $exe $target }
    if (-not $NoStartMenuShortcut) { New-AetherShortcut (Join-Path ([Environment]::GetFolderPath('Programs')) 'Aether\Aether.lnk') $exe $target }
    Write-Host "`nAether installed successfully: $target" -ForegroundColor Green
    Write-Host 'User settings and library are preserved in %LOCALAPPDATA%\Aether.' -ForegroundColor Gray
    if (-not $NoLaunch) {
        $answer = Read-Host 'Launch Aether now? [Y/n]'
        if ($answer -notin @('n','N','no','NO')) { Start-Process -FilePath $exe -WorkingDirectory $target }
    }
}
catch {
    Write-Host "`nInstallation failed: $($_.Exception.Message)" -ForegroundColor Red
    exit 1
}
