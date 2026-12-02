param(
    [string]$Configuration = "Release",
    [switch]$SkipTests
)

$ErrorActionPreference = "Stop"
$RepoRoot = Resolve-Path (Join-Path $PSScriptRoot "..")
$Dotnet = if (Test-Path "$env:USERPROFILE\.dotnet\dotnet.exe") { "$env:USERPROFILE\.dotnet\dotnet.exe" } else { "dotnet" }
$LocalFeed = Join-Path $env:USERPROFILE ".nuget\local-feed"
$sourceArgs = if (Test-Path $LocalFeed) { @("--source", $LocalFeed) } else { @() }

Write-Host "Building Elino solution ($Configuration)..."
& $Dotnet build (Join-Path $RepoRoot "Elino.sln") -c $Configuration @sourceArgs
if ($LASTEXITCODE -ne 0) { throw "Build failed." }

if (-not $SkipTests) {
    Write-Host "Running automated tests..."
    & $Dotnet test (Join-Path $RepoRoot "Elino.sln") -c $Configuration --no-build --verbosity normal
    if ($LASTEXITCODE -ne 0) { throw "Tests failed." }
}
