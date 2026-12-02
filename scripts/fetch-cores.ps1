param(
    [string]$XrayTag = "v26.11.9",
    [string]$SingBoxTag = "v1.14.7",
    [ValidateSet("win-x64", "win-arm64")]
    [string]$Rid = "win-x64",
    [string]$OutputCoresRoot = ""
)

$ErrorActionPreference = "Stop"
$RepoRoot = Resolve-Path (Join-Path $PSScriptRoot "..")
if ([string]::IsNullOrWhiteSpace($OutputCoresRoot)) {
    $OutputCoresRoot = Join-Path $RepoRoot "artifacts\cores\$Rid"
}

$xrayDir = Join-Path $OutputCoresRoot "xray"
$sbDir = Join-Path $OutputCoresRoot "sing-box"
New-Item -ItemType Directory -Force $xrayDir, $sbDir | Out-Null

$tempDir = Join-Path $env:TEMP ("elino-fetch-" + [Guid]::NewGuid().ToString("N"))
New-Item -ItemType Directory -Force $tempDir | Out-Null

try {
    # 1. Xray-core
    $xrayAsset = if ($Rid -eq "win-arm64") { "Xray-windows-arm64-v8a.zip" } else { "Xray-windows-64.zip" }
    $xrayBaseUrl = "https://github.com/XTLS/Xray-core/releases/download/$XrayTag"
    $xrayZip = Join-Path $tempDir $xrayAsset
    $xrayDgst = Join-Path $tempDir "$xrayAsset.dgst"

    Write-Host "Downloading Xray-core $XrayTag ($xrayAsset)..."
    curl.exe -4 -fL "$xrayBaseUrl/$xrayAsset" -o $xrayZip
    curl.exe -4 -fL "$xrayBaseUrl/$xrayAsset.dgst" -o $xrayDgst

    $expectedXraySha = (Get-Content $xrayDgst | Where-Object { $_ -match "^SHA2-256=" }) -replace "^SHA2-256=\s*", ""
    $actualXraySha = (Get-FileHash $xrayZip -Algorithm SHA256).Hash.ToLowerInvariant()
    if ($actualXraySha -ne $expectedXraySha.Trim().ToLowerInvariant()) {
        throw "Xray-core ZIP SHA256 mismatch! Expected $expectedXraySha, got $actualXraySha"
    }
    Write-Host "Verified Xray-core ZIP SHA-256: $actualXraySha"

    $xrayExtract = Join-Path $tempDir "xray-extract"
    Expand-Archive -Path $xrayZip -DestinationPath $xrayExtract -Force
    Copy-Item (Join-Path $xrayExtract "*") $xrayDir -Force
    $xrayExeSha = (Get-FileHash (Join-Path $xrayDir "xray.exe") -Algorithm SHA256).Hash.ToLowerInvariant()
    Set-Content -Path (Join-Path $xrayDir "xray.exe.sha256") -Value "$xrayExeSha  xray.exe"

    # 2. sing-box
    $sbVer = $SingBoxTag.TrimStart('v')
    $sbAsset = if ($Rid -eq "win-arm64") { "sing-box-$sbVer-windows-arm64.zip" } else { "sing-box-$sbVer-windows-amd64.zip" }
    $sbRelease = Invoke-RestMethod "https://api.github.com/repos/SagerNet/sing-box/releases/tags/$SingBoxTag" -Headers @{"User-Agent"="Elino-Builder"}
    $assetObj = $sbRelease.assets | Where-Object { $_.name -eq $sbAsset } | Select-Object -First 1
    if (-not $assetObj) { throw "Asset $sbAsset not found in sing-box release $SingBoxTag" }

    $expectedSbSha = if ($assetObj.digest -match "^sha256:(.+)$") { $Matches[1].ToLowerInvariant() } else { throw "No sha256 digest on GitHub release asset $sbAsset" }
    $sbZip = Join-Path $tempDir $sbAsset

    Write-Host "Downloading sing-box $SingBoxTag ($sbAsset)..."
    curl.exe -4 -fL $assetObj.browser_download_url -o $sbZip
    $actualSbSha = (Get-FileHash $sbZip -Algorithm SHA256).Hash.ToLowerInvariant()
    if ($actualSbSha -ne $expectedSbSha) {
        throw "sing-box ZIP SHA256 mismatch! Expected $expectedSbSha, got $actualSbSha"
    }
    Write-Host "Verified sing-box ZIP SHA-256: $actualSbSha"

    $sbExtract = Join-Path $tempDir "sb-extract"
    Expand-Archive -Path $sbZip -DestinationPath $sbExtract -Force
    $sbExe = Get-ChildItem $sbExtract -Filter "sing-box.exe" -Recurse | Select-Object -First 1
    Copy-Item $sbExe.FullName (Join-Path $sbDir "sing-box.exe") -Force
    $sbExeSha = (Get-FileHash (Join-Path $sbDir "sing-box.exe") -Algorithm SHA256).Hash.ToLowerInvariant()
    Set-Content -Path (Join-Path $sbDir "sing-box.exe.sha256") -Value "$sbExeSha  sing-box.exe"

    Write-Host "Cores ready in $OutputCoresRoot"
}
finally {
    Remove-Item $tempDir -Recurse -Force -ErrorAction SilentlyContinue
}
