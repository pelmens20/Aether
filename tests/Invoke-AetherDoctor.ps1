[CmdletBinding()]
param(
    [Parameter(Position = 0)]
    [string]$ProjectRoot = (Split-Path -Parent $PSScriptRoot),
    [switch]$Build,
    [switch]$RunSmokeTest,
    [switch]$RunRegressionTests,
    [ValidateRange(3, 300)]
    [int]$SmokeTestSeconds = 12
)

$ErrorActionPreference = 'Stop'
Set-StrictMode -Version Latest

$script:Checks = [System.Collections.Generic.List[string]]::new()
$script:Failures = [System.Collections.Generic.List[string]]::new()
$script:Report = [System.Collections.Generic.List[string]]::new()

function Add-Check {
    param([string]$Name, [bool]$Passed, [string]$Detail = '')
    $line = if ($Passed) { "[PASS] $Name" } else { "[FAIL] $Name" }
    if ($Detail) { $line += " — $Detail" }
    $script:Report.Add($line)
    if ($Passed) { $script:Checks.Add($Name); Write-Host $line -ForegroundColor Green }
    else { $script:Failures.Add($Name); Write-Host $line -ForegroundColor Red }
}

function Resolve-AetherProject {
    param([string]$Candidate)
    $resolved = (Resolve-Path -LiteralPath $Candidate -ErrorAction Stop).Path
    $direct = Join-Path $resolved 'Aether.csproj'
    $nested = Join-Path $resolved 'src\Aether\Aether.csproj'
    if (Test-Path -LiteralPath $direct -PathType Leaf) { return $resolved }
    if (Test-Path -LiteralPath $nested -PathType Leaf) { return (Split-Path -Parent $nested) }
    throw "Aether.csproj was not found directly in '$resolved' or under src\Aether. Pass either the repository root or the folder containing Aether.csproj."
}

$sourceRoot = Resolve-AetherProject -Candidate $ProjectRoot
if ((Split-Path -Leaf (Split-Path -Parent $sourceRoot)) -eq 'src') { $repoRoot = Split-Path -Parent (Split-Path -Parent $sourceRoot) } else { $repoRoot = $sourceRoot }
if ((Split-Path -Leaf $sourceRoot) -ne 'Aether') {
    Add-Check 'Project folder name is Aether' $false "Resolved folder: $(Split-Path -Leaf $sourceRoot)"
}
else { Add-Check 'Project folder name is Aether' $true }

$projectFile = Join-Path $sourceRoot 'Aether.csproj'
$solutionFile = Join-Path $repoRoot 'Aether.sln'
$regressionProject = Join-Path $repoRoot 'tests\Aether.RegressionTests\Aether.RegressionTests.csproj'
$requiredFiles = @(
    'App.xaml',
    'App.xaml.cs',
    'Core\SettingsService.cs',
    'Desktop\StartupRecoveryWindow.cs',
    'Plugins\PluginManager.cs',
    'Services\DiagnosticReportService.cs',
    'Services\LogService.cs'
)
foreach ($relative in $requiredFiles) {
    Add-Check "Required source: $relative" (Test-Path -LiteralPath (Join-Path $sourceRoot $relative) -PathType Leaf)
}
Add-Check 'Solution file exists' (Test-Path -LiteralPath $solutionFile -PathType Leaf)
Add-Check 'Windows regression project exists' (Test-Path -LiteralPath $regressionProject -PathType Leaf)
Add-Check 'Solution includes the regression project' ((Get-Content -LiteralPath $solutionFile -Raw).Contains('Aether.RegressionTests.csproj'))
Add-Check 'Solution includes scanner integration and handle-guard projects' ((Get-Content -LiteralPath $solutionFile -Raw).Contains('Aether.ScannerIntegration.Tests.csproj') -and (Get-Content -LiteralPath $solutionFile -Raw).Contains('Aether.HandleGuard.Tests.csproj'))

# Verify the exact repair signatures that were missing in the repeated Stage 3.8.3 build log.
$startupRecovery = Get-Content -LiteralPath (Join-Path $sourceRoot 'Desktop\StartupRecoveryWindow.cs') -Raw
$diagnostic = Get-Content -LiteralPath (Join-Path $sourceRoot 'Services\DiagnosticReportService.cs') -Raw
$settings = Get-Content -LiteralPath (Join-Path $sourceRoot 'Core\SettingsService.cs') -Raw
$plugins = Get-Content -LiteralPath (Join-Path $sourceRoot 'Plugins\PluginManager.cs') -Raw
Add-Check 'StartupRecoveryWindow has System.IO import' ($startupRecovery -match '(?m)^using System\.IO;')
Add-Check 'DiagnosticReportService has System.IO import' ($diagnostic -match '(?m)^using System\.IO;')
Add-Check 'SettingsService uses valid logger call' ($settings.Contains('LogService.Error("Primary settings file is invalid: " + primaryError);') -and -not $settings.Contains('LogService.Error("Primary settings file is invalid", primaryError);'))
Add-Check 'PluginManager exposes the validated catalog consumed by UI and tests' ($plugins.Contains('public static IReadOnlyList<PluginInfo> GetCatalog()') -and $plugins.Contains('CanToggle'))
Add-Check 'PluginManager rejects traversal/absolute plugin IDs' ($plugins.Contains('IsValidPluginId') -and $plugins.Contains('MaxPluginIdLength'))
Add-Check 'PluginManager reads bounded manifests through guarded handles' ($plugins.Contains('TryOpenReadFileWithinDirectory') -and $plugins.Contains('MaxManifestBytes'))
Add-Check 'PluginManager validates plugin assemblies through guarded handles' ($plugins.Contains('TryOpenFileHandleWithinDirectory') -and $plugins.Contains('MaxPluginAssemblyBytes'))
Add-Check 'PluginManager bounds plugin initialization and shutdown waits' ($plugins.Contains('PluginInitializationTimeout') -and $plugins.Contains('totalShutdownBudget'))

# Detect accidental nested patch extraction, a common cause of repeating the same compiler errors.
$misplacedCandidates = @(
    (Join-Path $sourceRoot 'src\Aether\Core\SettingsService.cs'),
    (Join-Path $sourceRoot 'payload\Core\SettingsService.cs'),
    (Join-Path $sourceRoot 'Aether\Core\SettingsService.cs')
)
$misplaced = @($misplacedCandidates | Where-Object { Test-Path -LiteralPath $_ -PathType Leaf })
Add-Check 'No repair payload copied into a nested directory' ($misplaced.Count -eq 0) ($misplaced -join '; ')

$csproj = Get-Content -LiteralPath $projectFile -Raw
Add-Check 'Project targets .NET 8 Windows' ($csproj -match '<TargetFramework>net8\.0-windows')
Add-Check 'WPF is enabled' ($csproj -match '<UseWPF>true</UseWPF>')

$dotnetCommand = Get-Command dotnet -ErrorAction SilentlyContinue
if ($dotnetCommand) {
    $sdkOutput = @(& dotnet --list-sdks 2>&1)
    $sdkExit = $LASTEXITCODE
    $sdk8 = @($sdkOutput | Where-Object { $_ -match '^8\.' })
    Add-Check '.NET 8 SDK is installed' ($sdkExit -eq 0 -and $sdk8.Count -gt 0) (($sdkOutput -join ' | '))
    $runtimeOutput = @(& dotnet --list-runtimes 2>&1)
    Add-Check '.NET runtime command is available' ($LASTEXITCODE -eq 0) (($runtimeOutput -join ' | '))
}
else {
    Add-Check '.NET SDK command is available' $false 'dotnet.exe was not found in PATH'
}

# Run the dependency-light validator if Python is available.
$python = Get-Command py -ErrorAction SilentlyContinue
if (-not $python) { $python = Get-Command python -ErrorAction SilentlyContinue }
$staticValidator = Join-Path $repoRoot 'tests\Validate-Aether-Static.py'
if ($python -and (Test-Path -LiteralPath $staticValidator -PathType Leaf)) {
    $staticOutput = @(& $python.Source $staticValidator 2>&1)
    $staticExit = $LASTEXITCODE
    Add-Check 'Static source validator completed' ($staticExit -eq 0) (($staticOutput | Select-Object -Last 2) -join ' | ')
    $script:Report.AddRange([string[]]$staticOutput)
}
else {
    Add-Check 'Static source validator available' $false 'Python launcher or tests/Validate-Aether-Static.py not found'
}

$reportDirectory = Join-Path $repoRoot '.aether-reports'
New-Item -ItemType Directory -Path $reportDirectory -Force | Out-Null
$reportPath = Join-Path $reportDirectory ('doctor-' + (Get-Date -Format 'yyyyMMdd-HHmmss') + '.log')

if ($Build) {
    if (-not $dotnetCommand) {
        Add-Check 'Build requested' $false 'Install .NET 8 SDK first'
    }
    else {
        $buildTarget = if (Test-Path -LiteralPath $solutionFile -PathType Leaf) { $solutionFile } else { $projectFile }
        Push-Location $repoRoot
        try {
            $restoreOutput = @(& dotnet restore $buildTarget --verbosity minimal 2>&1)
            $restoreExit = $LASTEXITCODE
            $script:Report.Add('--- dotnet restore ---')
            $script:Report.AddRange([string[]]$restoreOutput)
            Add-Check 'dotnet restore' ($restoreExit -eq 0) "exit=$restoreExit"

            if ($restoreExit -eq 0) {
                $buildOutput = @(& dotnet build $buildTarget -c Release --no-restore --no-incremental --verbosity minimal 2>&1)
                $buildExit = $LASTEXITCODE
                $script:Report.Add('--- dotnet build ---')
                $script:Report.AddRange([string[]]$buildOutput)
                Add-Check 'dotnet build Release' ($buildExit -eq 0) "exit=$buildExit"
            }
        }
        finally { Pop-Location }
    }
}

if ($RunSmokeTest) {
    $smokeScript = Join-Path $repoRoot 'tests\Validate-Aether.ps1'
    if (-not (Test-Path -LiteralPath $smokeScript -PathType Leaf)) {
        Add-Check 'Smoke-test script exists' $false
    }
    else {
        $smokeOutput = @(& $smokeScript -SmokeTest -SmokeTestSeconds $SmokeTestSeconds 2>&1)
        $smokeExit = $LASTEXITCODE
        $script:Report.Add('--- smoke test ---')
        $script:Report.AddRange([string[]]$smokeOutput)
        Add-Check 'Safe-mode smoke test' ($smokeExit -eq 0) "exit=$smokeExit"
    }
}


if ($RunRegressionTests) {
    $regressionScript = Join-Path $repoRoot 'tests\Run-Aether-RegressionTests.ps1'
    if (-not (Test-Path -LiteralPath $regressionScript -PathType Leaf)) {
        Add-Check 'Regression test script exists' $false
    }
    else {
        $regressionOutput = @(& $regressionScript -ProjectRoot $repoRoot -Configuration Release -NoBuild:$Build 2>&1)
        $regressionExit = $LASTEXITCODE
        $script:Report.Add('--- Windows regression tests ---')
        $script:Report.AddRange([string[]]$regressionOutput)
        Add-Check 'Windows regression suite' ($regressionExit -eq 0) "exit=$regressionExit"
    }
}

$script:Report.Insert(0, "Aether Doctor — $(Get-Date -Format o)")
$script:Report.Insert(1, "Project: [local project root omitted]")
$script:Report.Add('')
$script:Report.Add("Passed: $($script:Checks.Count); Failed: $($script:Failures.Count)")
$script:Report | Set-Content -LiteralPath $reportPath -Encoding UTF8
Write-Host "`nDoctor report: $reportPath" -ForegroundColor Cyan
Write-Host "Passed: $($script:Checks.Count); Failed: $($script:Failures.Count)" -ForegroundColor Cyan
if ($script:Failures.Count -gt 0) { exit 1 }
exit 0
