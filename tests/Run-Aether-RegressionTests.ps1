[CmdletBinding()]
param(
    [string]$ProjectRoot = (Split-Path -Parent $PSScriptRoot),
    [ValidateSet('Debug', 'Release')]
    [string]$Configuration = 'Release',
    [switch]$NoBuild
)

$ErrorActionPreference = 'Stop'
Set-StrictMode -Version Latest

function Resolve-AetherRoot([string]$Candidate) {
    $resolved = (Resolve-Path -LiteralPath $Candidate -ErrorAction Stop).Path
    if (Test-Path -LiteralPath (Join-Path $resolved 'Aether.sln') -PathType Leaf) { return $resolved }
    if (Test-Path -LiteralPath (Join-Path $resolved '..\..\Aether.sln') -PathType Leaf) {
        return (Resolve-Path -LiteralPath (Join-Path $resolved '..\..')).Path
    }
    throw "Aether.sln not found under '$resolved'. Pass repository root D:\game\Aether."
}

$repoRoot = Resolve-AetherRoot $ProjectRoot
$testProject = Join-Path $repoRoot 'tests\Aether.RegressionTests\Aether.RegressionTests.csproj'
if (-not (Test-Path -LiteralPath $testProject -PathType Leaf)) {
    throw "Regression test project is missing: $testProject"
}
$dotnet = Get-Command dotnet -ErrorAction SilentlyContinue
if (-not $dotnet) { throw '.NET 8 SDK is required to run Aether regression tests.' }

$reportDirectory = Join-Path $repoRoot '.aether-reports'
New-Item -ItemType Directory -Path $reportDirectory -Force | Out-Null
$reportPath = Join-Path $reportDirectory ('regression-' + (Get-Date -Format 'yyyyMMdd-HHmmss') + '.log')
$report = [System.Collections.Generic.List[string]]::new()
$overallExitCode = 0

function Add-StepOutput {
    param([string]$Name, [object[]]$Output, [int]$ExitCode)
    $report.Add("--- $Name (exit=$ExitCode) ---")
    foreach ($line in $Output) {
        $text = [string]$line
        $report.Add($text)
        Write-Host $text
    }
}

function Save-RegressionReport {
    $report.Insert(0, 'Aether Windows regression tests — ' + (Get-Date -Format o))
    $report.Insert(1, 'Project: [local path omitted]')
    $report.Insert(2, 'Configuration: ' + $Configuration)
    $report.Insert(3, 'Build skipped: ' + [bool]$NoBuild)
    $report.Add('Final exit code: ' + $overallExitCode)
    $report | Set-Content -LiteralPath $reportPath -Encoding UTF8
    Write-Host "Regression report: $reportPath" -ForegroundColor Cyan
}

Write-Host 'Aether Windows regression tests' -ForegroundColor Cyan
Write-Host 'The runner uses a disposable data directory and never touches the real %LOCALAPPDATA%\Aether folder.' -ForegroundColor Cyan

if (-not $NoBuild) {
    $restoreOutput = @(& $dotnet.Source restore $testProject --verbosity minimal 2>&1)
    $restoreExit = $LASTEXITCODE
    Add-StepOutput 'dotnet restore regression project' $restoreOutput $restoreExit
    if ($restoreExit -ne 0) {
        $overallExitCode = $restoreExit
        Save-RegressionReport
        exit $overallExitCode
    }

    $buildOutput = @(& $dotnet.Source build $testProject --configuration $Configuration --no-restore --no-incremental --verbosity minimal 2>&1)
    $buildExit = $LASTEXITCODE
    Add-StepOutput 'dotnet build regression project' $buildOutput $buildExit
    if ($buildExit -ne 0) {
        $overallExitCode = $buildExit
        Save-RegressionReport
        exit $overallExitCode
    }
}

$workerOutput = Join-Path $repoRoot ("src\Aether\bin\" + $Configuration + "\net8.0-windows10.0.19041.0\Aether.exe")
$previousWorkerOverride = $env:AETHER_PLUGIN_WORKER_EXECUTABLE
if (Test-Path -LiteralPath $workerOutput -PathType Leaf) {
    $env:AETHER_PLUGIN_WORKER_EXECUTABLE = $workerOutput
} else {
    $env:AETHER_PLUGIN_WORKER_EXECUTABLE = $null
    $report.Add('Isolated plugin worker integration: SKIPPED — built Aether.exe was not found at the expected output path.')
}
try {
    $runOutput = @(& $dotnet.Source run --project $testProject --configuration $Configuration --no-build --no-restore 2>&1)
    $runExit = $LASTEXITCODE
    Add-StepOutput 'dotnet run regression executable' $runOutput $runExit
    $overallExitCode = $runExit
} finally {
    $env:AETHER_PLUGIN_WORKER_EXECUTABLE = $previousWorkerOverride
}
Save-RegressionReport
if ($overallExitCode -ne 0) { exit $overallExitCode }
exit 0
