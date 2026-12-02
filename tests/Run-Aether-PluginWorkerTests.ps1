[CmdletBinding()]
param(
    [ValidateSet('Debug', 'Release')]
    [string]$Configuration = 'Release',
    [switch]$NoBuild
)

$ErrorActionPreference = 'Stop'
$projectPath = Join-Path $PSScriptRoot 'Aether.PluginWorker.Tests/Aether.PluginWorker.Tests.csproj'
if (-not (Get-Command dotnet -ErrorAction SilentlyContinue)) {
    throw 'The .NET 8 SDK is required to run plugin worker environment tests.'
}
if (-not (Test-Path -LiteralPath $projectPath -PathType Leaf)) {
    throw "Plugin worker test project was not found: $projectPath"
}

$arguments = @('run', '--project', $projectPath, '--configuration', $Configuration)
if ($NoBuild) { $arguments += '--no-build'; $arguments += '--no-restore' }
& dotnet @arguments
$exitCode = $LASTEXITCODE
if ($exitCode -ne 0) { throw "Plugin worker tests failed with exit code $exitCode." }
exit 0
