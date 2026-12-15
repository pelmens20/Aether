[CmdletBinding()]
param(
    [switch]$Visible
)
Set-StrictMode -Version Latest
$ErrorActionPreference = 'Stop'

# Resolve project root even if $PSScriptRoot is empty (some hosts).
$root = $PSScriptRoot
if ([string]::IsNullOrWhiteSpace($root)) {
    if ($MyInvocation.MyCommand.Path) {
        $root = Split-Path -Parent $MyInvocation.MyCommand.Path
    } else {
        $root = (Get-Location).Path
    }
}
$root = [System.IO.Path]::GetFullPath($root)

$logDir = Join-Path $env:LOCALAPPDATA 'Aether\logs'
$logFile = Join-Path $logDir 'launcher.log'
New-Item -ItemType Directory -Path $logDir -Force | Out-Null

function Write-LauncherLog([string]$Message) {
    $line = "{0:u} {1}" -f [DateTime]::UtcNow, $Message
    try { Add-Content -LiteralPath $logFile -Value $line -Encoding UTF8 } catch { }
    if ($Visible) { Write-Host $line }
}

function Get-LogTail([int]$Lines = 40) {
    if (-not (Test-Path -LiteralPath $logFile -PathType Leaf)) { return '' }
    try {
        $content = Get-Content -LiteralPath $logFile -Tail $Lines -ErrorAction SilentlyContinue
        if ($null -eq $content) { return '' }
        return ($content -join "`r`n")
    } catch { return '' }
}

function Show-UiMessage([string]$Title, [string]$Message, [string]$Icon = 'Information') {
    Write-LauncherLog ("UI: {0} — {1}" -f $Title, ($Message -replace "`r?`n", ' | '))
    try {
        Add-Type -AssemblyName PresentationFramework -ErrorAction Stop
        $image = switch ($Icon) {
            'Error' { [System.Windows.MessageBoxImage]::Error }
            'Warning' { [System.Windows.MessageBoxImage]::Warning }
            default { [System.Windows.MessageBoxImage]::Information }
        }
        [System.Windows.MessageBox]::Show($Message, $Title, 'OK', $image) | Out-Null
        return
    } catch { }
    try {
        Add-Type -AssemblyName System.Windows.Forms -ErrorAction Stop
        $icon = switch ($Icon) {
            'Error' { [System.Windows.Forms.MessageBoxIcon]::Error }
            'Warning' { [System.Windows.Forms.MessageBoxIcon]::Warning }
            default { [System.Windows.Forms.MessageBoxIcon]::Information }
        }
        [System.Windows.Forms.MessageBox]::Show($Message, $Title, 'OK', $icon) | Out-Null
        return
    } catch { }
    if ($Visible) { Write-Host $Message -ForegroundColor Yellow }
}

function Show-LauncherError([string]$Message) {
    $tail = Get-LogTail 40
    $full = $Message
    if ($tail) {
        $full = $Message + "`r`n`r`n--- последние строки launcher.log ---`r`n" + $tail
    }
    $full = $full + "`r`n`r`nПолный журнал:`r`n$logFile`r`n`r`nДля диагностики запустите Start-Aether-Debug.cmd"
    Show-UiMessage 'Aether — ошибка запуска' $full 'Error'
}

function Find-AetherExe([string]$Root) {
    $candidates = @(
        (Join-Path $Root 'Aether.exe'),
        (Join-Path $Root 'artifacts\publish\Aether\Aether.exe'),
        (Join-Path $Root 'src\Aether\bin\Release\net8.0-windows10.0.19041.0\win-x64\Aether.exe'),
        (Join-Path $Root 'src\Aether\bin\Release\net8.0-windows10.0.19041.0\Aether.exe'),
        (Join-Path $Root 'src\Aether\bin\Debug\net8.0-windows10.0.19041.0\Aether.exe')
    )
    foreach ($path in $candidates) {
        if (Test-Path -LiteralPath $path -PathType Leaf) { return $path }
    }
    return $null
}

function Get-DotNetPath {
    $cmd = Get-Command dotnet -ErrorAction SilentlyContinue
    if ($cmd) { return $cmd.Source }
    $fallback = @(
        (Join-Path $env:ProgramFiles 'dotnet\dotnet.exe'),
        (Join-Path ${env:ProgramFiles(x86)} 'dotnet\dotnet.exe'),
        (Join-Path $env:LOCALAPPDATA 'Microsoft\dotnet\dotnet.exe')
    ) | Where-Object { $_ -and (Test-Path -LiteralPath $_ -PathType Leaf) } | Select-Object -First 1
    return $fallback
}

try {
    Write-LauncherLog ("Launcher start. Root={0} Visible={1} User={2}" -f $root, [bool]$Visible, $env:USERNAME)

    $exe = Find-AetherExe -Root $root

    if (-not $exe) {
        $project = Join-Path $root 'src\Aether\Aether.csproj'
        if (-not (Test-Path -LiteralPath $project -PathType Leaf)) {
            throw @"
Не найден ни Aether.exe, ни исходники (src\Aether\Aether.csproj).

Распакуйте полный архив проекта в отдельную папку и запускайте Start-Aether.vbs из корня этой папки.

Текущая папка: $root
"@
        }

        $dotnet = Get-DotNetPath
        if (-not $dotnet) {
            throw @"
Не найден .NET SDK (команда dotnet).

1) Установите .NET 8 SDK: https://dotnet.microsoft.com/download/dotnet/8.0
2) Закройте и снова откройте проводник / PowerShell
3) Запустите Start-Aether.vbs ещё раз

Нужен именно SDK (не только Runtime), с поддержкой Windows Desktop / WPF.
"@
        }

        Write-LauncherLog ("Using dotnet: {0}" -f $dotnet)
        $sdkList = & $dotnet --list-sdks 2>&1 | Out-String
        Write-LauncherLog ("dotnet --list-sdks:`r`n{0}" -f $sdkList.Trim())
        if ($sdkList -notmatch '(?m)^8\.') {
            throw @"
Установлен dotnet, но нет SDK 8.x.

Сейчас:
$sdkList

Установите .NET 8 SDK:
https://dotnet.microsoft.com/download/dotnet/8.0
"@
        }

        $output = Join-Path $root 'artifacts\publish\Aether'
        New-Item -ItemType Directory -Path $output -Force | Out-Null

        Show-UiMessage 'Aether' @"
Первый запуск: идёт сборка приложения.

Это может занять 1–5 минут (скачивание NuGet-пакетов и publish).
Окно Aether откроется автоматически после сборки.

Не закрывайте процесс. Журнал:
$logFile
"@ 'Information'

        Write-LauncherLog 'Starting restore + publish (self-contained win-x64 Release).'
        Push-Location $root
        try {
            & $dotnet restore $project --verbosity minimal *>> $logFile 2>&1
            if ($LASTEXITCODE -ne 0) {
                throw "dotnet restore завершился с кодом $LASTEXITCODE. Проверьте интернет и доступ к nuget.org."
            }

            & $dotnet publish $project `
                --configuration Release `
                --runtime win-x64 `
                --self-contained true `
                -p:PublishSingleFile=false `
                -p:DebugType=None `
                -p:DebugSymbols=false `
                --output $output `
                --verbosity minimal *>> $logFile 2>&1

            if ($LASTEXITCODE -ne 0) {
                throw "dotnet publish завершился с кодом $LASTEXITCODE. Смотрите ошибки компиляции в launcher.log."
            }
        }
        finally {
            Pop-Location
        }

        $exe = Join-Path $output 'Aether.exe'
        if (-not (Test-Path -LiteralPath $exe -PathType Leaf)) {
            throw "Сборка завершилась без ошибок, но файл не найден:`r`n$exe"
        }
        Write-LauncherLog ("Publish OK: {0}" -f $exe)
    }
    else {
        Write-LauncherLog ("Using existing binary: {0}" -f $exe)
    }

    # Avoid silent no-op if a hung Aether process holds the single-instance mutex.
    $existing = @(Get-Process -Name 'Aether' -ErrorAction SilentlyContinue)
    if ($existing.Count -gt 0) {
        Write-LauncherLog ("Found existing Aether process(es): {0}" -f (($existing | ForEach-Object { $_.Id }) -join ', '))
        Show-UiMessage 'Aether' @"
Aether уже запущен (PID: $(($existing | ForEach-Object { $_.Id }) -join ', ')).

Если окна не видно:
1) Проверьте панель задач
2) Или завершите процесс Aether в Диспетчере задач и запустите снова
"@ 'Warning'
        exit 0
    }

    $workDir = Split-Path -Parent $exe
    Write-LauncherLog ("Starting GUI: {0}" -f $exe)
    $proc = Start-Process -FilePath $exe -ArgumentList '--normal-mode' -WorkingDirectory $workDir -PassThru
    if (-not $proc) {
        throw "Start-Process не вернул процесс для:`r`n$exe"
    }

    Start-Sleep -Milliseconds 1200
    if ($proc.HasExited) {
        $code = $proc.ExitCode
        Write-LauncherLog ("Aether exited immediately with code {0}" -f $code)
        $bootLog = Join-Path $env:LOCALAPPDATA 'Aether\boot.log'
        $bootTail = ''
        if (Test-Path -LiteralPath $bootLog) {
            $bootTail = (Get-Content -LiteralPath $bootLog -Tail 20 -ErrorAction SilentlyContinue) -join "`r`n"
        }
        throw @"
Aether.exe запустился и сразу завершился (код $code).

Частые причины:
- ошибка в ShellWindow / темах / настройках
- повреждённая сборка
- отсутствует зависимость Windows

boot.log:
$bootTail

Полный boot.log: $bootLog
"@
    }

    Write-LauncherLog ("Aether is running. PID={0}" -f $proc.Id)
    if ($Visible) {
        Write-Host ("Aether запущен, PID {0}" -f $proc.Id) -ForegroundColor Green
    }
}
catch {
    Show-LauncherError $_.Exception.Message
    exit 1
}
