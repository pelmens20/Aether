[CmdletBinding()]
param(
    [ValidateSet('Debug', 'Release')]
    [string]$Configuration = 'Release',
    [string]$ProjectRoot = (Split-Path -Parent $PSScriptRoot),
    [switch]$NoBuild
)

$ErrorActionPreference = 'Stop'
$projectPath = Join-Path $ProjectRoot 'tests/Aether.ScannerIntegration.Tests/Aether.ScannerIntegration.Tests.csproj'

if (-not (Get-Command dotnet -ErrorAction SilentlyContinue)) {
    throw 'The .NET 8 SDK is required to run the scanner integration tests.'
}
if (-not (Test-Path -LiteralPath $projectPath -PathType Leaf)) {
    throw "Scanner integration test project was not found: $projectPath"
}

$runArguments = @('run', '--project', $projectPath, '--configuration', $Configuration)
if ($NoBuild) { $runArguments += @('--no-build', '--no-restore') }
& dotnet @runArguments
$exitCode = $LASTEXITCODE
if ($exitCode -ne 0) {
    throw "Scanner integration tests failed with exit code $exitCode."
}
exit 0
