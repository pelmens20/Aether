[CmdletBinding()]
param(
    [ValidateSet('Debug', 'Release')]
    [string]$Configuration = 'Release'
)

$ErrorActionPreference = 'Stop'
$projectPath = Join-Path $PSScriptRoot 'Aether.HandleGuard.Tests/Aether.HandleGuard.Tests.csproj'

if (-not (Get-Command dotnet -ErrorAction SilentlyContinue)) {
    Write-Error 'The .NET 8 SDK is required to run the handle-guard tests.'
    exit 2
}
if (-not (Test-Path -LiteralPath $projectPath -PathType Leaf)) {
    Write-Error "Handle-guard test project was not found: $projectPath"
    exit 2
}

& dotnet run --project $projectPath --configuration $Configuration
$exitCode = $LASTEXITCODE
if ($exitCode -ne 0) {
    Write-Error "Handle-guard tests failed with exit code $exitCode."
}
exit $exitCode
