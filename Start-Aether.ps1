[CmdletBinding()]
param()
Set-StrictMode -Version Latest
$ErrorActionPreference = 'Stop'
$root = $PSScriptRoot
$logDir = Join-Path $env:LOCALAPPDATA 'Aether\logs'
$logFile = Join-Path $logDir 'launcher.log'
New-Item -ItemType Directory -Path $logDir -Force | Out-Null
function Write-LauncherLog([string]$Message) {
    Add-Content -LiteralPath $logFile -Value ("{0:u} {1}" -f [DateTime]::UtcNow, $Message) -Encoding UTF8
}
function Show-LauncherError([string]$Message) {
    Write-LauncherLog $Message
    try {
        Add-Type -AssemblyName PresentationFramework
        [System.Windows.MessageBox]::Show($Message + "`n`nЖурнал: $logFile", 'Aether — запуск', 'OK', 'Error') | Out-Null
    } catch { }
}
try {
    $exeCandidates = @(
        (Join-Path $root 'Aether.exe'),
        (Join-Path $root 'artifacts\publish\Aether\Aether.exe'),
        (Join-Path $root 'src\Aether\bin\Release\net8.0-windows10.0.19041.0\Aether.exe')
    )
    $exe = $exeCandidates | Where-Object { Test-Path -LiteralPath $_ -PathType Leaf } | Select-Object -First 1
    if (-not $exe) {
        $project = Join-Path $root 'src\Aether\Aether.csproj'
        if (-not (Test-Path -LiteralPath $project)) { throw 'Aether.exe and source project were not found. Extract the full repository or install a release package.' }
        $dotnet = Get-Command dotnet -ErrorAction SilentlyContinue
        if (-not $dotnet) { throw '.NET 8 SDK is required for the first source build. Install it from https://dotnet.microsoft.com/download/dotnet/8.0 and run Start-Aether.vbs again.' }
        $output = Join-Path $root 'artifacts\publish\Aether'
        New-Item -ItemType Directory -Path $output -Force | Out-Null
        Write-LauncherLog 'Starting hidden self-contained publish.'
        Push-Location $root
        try {
            & $dotnet.Source publish $project --configuration Release --runtime win-x64 --self-contained true -p:PublishSingleFile=false -p:DebugType=None -p:DebugSymbols=false --output $output *> $logFile
            if ($LASTEXITCODE -ne 0) { throw "dotnet publish failed with exit code $LASTEXITCODE. See launcher.log." }
        } finally { Pop-Location }
        $exe = Join-Path $output 'Aether.exe'
    }
    if (-not (Test-Path -LiteralPath $exe -PathType Leaf)) { throw 'Build finished but Aether.exe was not created.' }
    Write-LauncherLog ("Starting GUI process: {0}" -f $exe)
    Start-Process -FilePath $exe -ArgumentList '--normal-mode' -WorkingDirectory (Split-Path -Parent $exe) | Out-Null
}
catch { Show-LauncherError $_.Exception.Message; exit 1 }
