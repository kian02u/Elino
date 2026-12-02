$ErrorActionPreference = "Stop"
$RepoRoot = Resolve-Path (Join-Path $PSScriptRoot "..")
$Dotnet = if (Test-Path "$env:USERPROFILE\.dotnet\dotnet.exe") { "$env:USERPROFILE\.dotnet\dotnet.exe" } else { "dotnet" }

& $Dotnet run --project (Join-Path $PSScriptRoot "AssetBuilder\AssetBuilder.csproj") -- $RepoRoot
