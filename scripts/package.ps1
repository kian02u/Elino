param(
    [ValidateSet("win-x64", "win-arm64")]
    [string]$Rid = "win-x64",
    [string]$Version = "1.0.0",
    [switch]$FetchCores
)

$ErrorActionPreference = "Stop"
$RepoRoot = Resolve-Path (Join-Path $PSScriptRoot "..")
$ArtifactsDir = Join-Path $RepoRoot "artifacts"
$PublishDir = Join-Path $ArtifactsDir $Rid

if ($FetchCores) {
    & (Join-Path $PSScriptRoot "fetch-cores.ps1") -Rid $Rid
}

& (Join-Path $PSScriptRoot "publish.ps1") -Rid $Rid -Configuration Release

# Copy top-level Elino.exe for convenience and create portable staging folder with portable.flag
Copy-Item (Join-Path $PublishDir "Elino.exe") (Join-Path $ArtifactsDir "Elino.exe") -Force
Copy-Item (Join-Path $RepoRoot "LICENSE") $PublishDir -Force
Copy-Item (Join-Path $RepoRoot "THIRD-PARTY-NOTICES.md") $PublishDir -Force

$PortableTemp = Join-Path $ArtifactsDir "portable-stage-$Rid"
if (Test-Path $PortableTemp) { Remove-Item $PortableTemp -Recurse -Force }
Copy-Item $PublishDir $PortableTemp -Recurse -Force
Set-Content -Path (Join-Path $PortableTemp "portable.flag") -Value "portable=true"

$PortableZip = Join-Path $ArtifactsDir "Elino-Portable.zip"
if (Test-Path $PortableZip) { Remove-Item $PortableZip -Force }
Compress-Archive -Path (Join-Path $PortableTemp "*") -DestinationPath $PortableZip -CompressionLevel Optimal
Remove-Item $PortableTemp -Recurse -Force

# Optional Authenticode signing when certificate path is supplied
if (-not [string]::IsNullOrWhiteSpace($env:ELINO_SIGN_PFX) -and (Test-Path $env:ELINO_SIGN_PFX)) {
    Write-Host "Signing executables with Authenticode certificate..."
    $signtool = Get-Command signtool.exe -ErrorAction SilentlyContinue
    if ($signtool) {
        & $signtool.Source sign /fd SHA256 /f $env:ELINO_SIGN_PFX /p $env:ELINO_SIGN_PASSWORD /tr http://timestamp.digicert.com /td SHA256 (Join-Path $PublishDir "Elino.exe") (Join-Path $PublishDir "Elino.PrivilegedHelper.exe") (Join-Path $ArtifactsDir "Elino.exe")
    }
}

# Build Windows Installer via Inno Setup 6
$isccCandidates = @(
    "$env:LOCALAPPDATA\Programs\Inno Setup 6\ISCC.exe",
    "C:\Program Files (x86)\Inno Setup 6\ISCC.exe",
    "C:\Program Files\Inno Setup 6\ISCC.exe"
)
$iscc = $isccCandidates | Where-Object { Test-Path $_ } | Select-Object -First 1
if (-not $iscc) {
    throw "Inno Setup 6 (ISCC.exe) was not found."
}

$IssPath = Join-Path $RepoRoot "installer\Elino.iss"
$maxAttempts = 3
for ($attempt = 1; $attempt -le $maxAttempts; $attempt++) {
    & $iscc "/DAppVersion=$Version" "/DPublishDir=$PublishDir" "/DOutputDir=$ArtifactsDir" $IssPath
    if ($LASTEXITCODE -eq 0) { break }
    if ($attempt -eq $maxAttempts) {
        throw "ISCC.exe failed with exit code $LASTEXITCODE"
    }
    Write-Warning "ISCC.exe failed with exit code $LASTEXITCODE (attempt $attempt/$maxAttempts). Retrying after brief delay..."
    Start-Sleep -Seconds 3
}

# Generate SHA256SUMS.txt
$ChecksumsPath = Join-Path $ArtifactsDir "SHA256SUMS.txt"
$Targets = @("Elino.exe", "Elino-Setup.exe", "Elino-Portable.zip")
$Lines = foreach ($t in $Targets) {
    $full = Join-Path $ArtifactsDir $t
    if (Test-Path $full) {
        $hash = (Get-FileHash $full -Algorithm SHA256).Hash.ToLowerInvariant()
        "$hash  $t"
    }
}
Set-Content -Path $ChecksumsPath -Value $Lines -Encoding UTF8

Write-Host "Packaging complete! Artifacts in ${ArtifactsDir}:"
Get-ChildItem $ArtifactsDir -File | Select-Object Name, Length
