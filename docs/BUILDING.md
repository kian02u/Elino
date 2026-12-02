# Building & Packaging Elino

## Prerequisites (Build Machine Only)

- Windows 10 or Windows 11 (x64)
- .NET 10.0 LTS SDK (`10.0.404` or newer `10.0.x`)
- Inno Setup 6 (`ISCC.exe`) for building `Elino-Setup.exe`

End users running the published `Elino.exe`, `Elino-Portable.zip`, or `Elino-Setup.exe` do **not** require Python, Node.js, Visual Studio, or a pre-installed .NET runtime.

## Build Steps

1. Generate multi-resolution ICO & installer BMP branding assets (already committed / regenerable):
   ```powershell
   dotnet run --project scripts/AssetBuilder/AssetBuilder.csproj -- .
   ```
2. Fetch and SHA-256 verify upstream `Xray-core` and `sing-box`:
   ```powershell
   powershell -ExecutionPolicy Bypass -File scripts/fetch-cores.ps1
   ```
3. Build solution and execute automated tests:
   ```powershell
   powershell -ExecutionPolicy Bypass -File scripts/build.ps1
   ```
4. Publish self-contained `Elino.exe`, `Elino.PrivilegedHelper.exe`, and create `Elino-Setup.exe`, `Elino-Portable.zip`, and `SHA256SUMS.txt`:
   ```powershell
   powershell -ExecutionPolicy Bypass -File scripts/package.ps1
   ```

## Unsigned Build Notice

Unless an Authenticode code-signing certificate is configured via `ELINO_SIGN_PFX` / `signtool.exe`, Windows SmartScreen may display an "Unknown Publisher" warning on freshly downloaded executables. Signing instructions are integrated into `scripts/package.ps1` and `.github/workflows/release.yml`.
