param(
    [ValidateSet("win-x64", "win-arm64")]
    [string]$Rid = "win-x64",
    [string]$Configuration = "Release",
    [switch]$NoRestore
)

$ErrorActionPreference = "Stop"
$RepoRoot = Resolve-Path (Join-Path $PSScriptRoot "..")
$Dotnet = if (Test-Path "$env:USERPROFILE\.dotnet\dotnet.exe") { "$env:USERPROFILE\.dotnet\dotnet.exe" } else { "dotnet" }
$OutDir = Join-Path $RepoRoot "artifacts\$Rid"
$LocalFeed = Join-Path $env:USERPROFILE ".nuget\local-feed"

if (Test-Path $OutDir) { Remove-Item $OutDir -Recurse -Force }
New-Item -ItemType Directory -Force $OutDir | Out-Null

$restoreArgs = if ($NoRestore) { @("--no-restore") } elseif (Test-Path $LocalFeed) { @("--source", $LocalFeed) } else { @() }

Write-Host "Publishing Elino.Desktop ($Rid)..."
$CoresSrc = Join-Path $RepoRoot "artifacts\cores\$Rid"
$BundledZip = Join-Path $RepoRoot "artifacts\obj-bundled-cores-$Rid.zip"
$bundleProps = @()
if (Test-Path $CoresSrc) {
    if (Test-Path $BundledZip) { Remove-Item $BundledZip -Force }
    Compress-Archive -Path (Join-Path $CoresSrc "*") -DestinationPath $BundledZip -CompressionLevel Optimal
    $bundleProps = @("-p:BundledCoresZip=$BundledZip")
}

try {
    $desktopArgs = @(
        "publish", (Join-Path $RepoRoot "src\Elino.Desktop\Elino.Desktop.csproj"),
        "-c", $Configuration,
        "-r", $Rid,
        "--self-contained", "true",
        "-p:PublishSingleFile=true",
        "-p:IncludeNativeLibrariesForSelfExtract=true",
        "-p:PublishTrimmed=false",
        "-o", $OutDir
    ) + $bundleProps + $restoreArgs
    & $Dotnet @desktopArgs
    if ($LASTEXITCODE -ne 0) { throw "Elino.Desktop publish failed." }
}
finally {
    if (Test-Path $BundledZip) { Remove-Item $BundledZip -Force -ErrorAction SilentlyContinue }
}

Write-Host "Publishing Elino.PrivilegedHelper ($Rid)..."
$helperArgs = @(
    "publish", (Join-Path $RepoRoot "src\Elino.PrivilegedHelper\Elino.PrivilegedHelper.csproj"),
    "-c", $Configuration,
    "-r", $Rid,
    "--self-contained", "true",
    "-p:PublishSingleFile=true",
    "-p:PublishTrimmed=false",
    "-o", $OutDir
) + $restoreArgs
& $Dotnet @helperArgs
if ($LASTEXITCODE -ne 0) { throw "Elino.PrivilegedHelper publish failed." }

# Copy verified cores if fetched
if (Test-Path $CoresSrc) {
    Copy-Item $CoresSrc (Join-Path $OutDir "cores") -Recurse -Force
}

# Remove PDBs from release output
Get-ChildItem $OutDir -Filter "*.pdb" -Recurse | Remove-Item -Force -ErrorAction SilentlyContinue
Write-Host "Published binary payload to $OutDir"
