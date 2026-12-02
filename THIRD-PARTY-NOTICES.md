# Third-Party Notices & Licensing

Elino integrates official, verified open-source libraries, fonts, and external networking cores.
Each component remains licensed under its respective open-source license below.

---

## 1. Bundled External Networking Cores

### Xray-core
- **Repository:** https://github.com/XTLS/Xray-core
- **Version:** v26.11.9 (or user-selected upstream tag)
- **License:** Mozilla Public License 2.0 (MPL-2.0)
- **Source Code:** https://github.com/XTLS/Xray-core
- **Notes:** Executed as an external verified process (`xray.exe`). Modifications to MPL-2.0 files, if any were ever made, would be published under MPL-2.0.

### sing-box
- **Repository:** https://github.com/SagerNet/sing-box
- **Version:** v1.14.7 (or user-selected upstream tag)
- **License:** GNU General Public License v3.0 or later (GPL-3.0-or-later) with additional upstream notices
- **Source Code:** https://github.com/SagerNet/sing-box
- **GPL-3.0 Compliance Notice:**
  When `sing-box.exe` is distributed alongside Elino (for example inside `Elino-Setup.exe` or `Elino-Portable.zip`), complete corresponding source code and full GPL-3.0 license text are provided alongside the release or via the upstream tagged source archive at `https://github.com/SagerNet/sing-box/archive/refs/tags/v1.14.7.tar.gz` (and mirrored with release source bundles). Executing an external GPL-3.0 binary does not waive distributor source-availability obligations when bundling the binary in the same distribution archive or installer.

---

## 2. .NET & UI NuGet Packages

- **Avalonia / Avalonia.Desktop / Avalonia.Themes.Fluent / Avalonia.Fonts.Inter / Avalonia.Controls.DataGrid** — MIT License (https://github.com/AvaloniaUI/Avalonia)
- **Svg.Controls.Skia.Avalonia / Svg.Skia** — MIT License (https://github.com/wieslawsoltes/Svg.Skia)
- **SkiaSharp** — MIT License (https://github.com/mono/SkiaSharp)
- **CommunityToolkit.Mvvm** — MIT License (https://github.com/CommunityToolkit/dotnet)
- **Microsoft.Data.Sqlite / Microsoft.Extensions.* / System.Security.Cryptography.ProtectedData** — MIT License (https://github.com/dotnet/runtime, https://github.com/dotnet/efcore)
- **Serilog / Serilog.Sinks.File / Serilog.Extensions.Logging** — Apache-2.0 License (https://github.com/serilog/serilog)
- **YamlDotNet** — MIT License (https://github.com/aaubry/YamlDotNet)
- **QRCoder** — MIT License (https://github.com/codebude/QRCoder)
- **ZXing.Net / ZXing.Net.Bindings.SkiaSharp** — Apache-2.0 License (https://github.com/micjahn/ZXing.Net)
- **Grpc.Net.Client / Grpc.Tools** — Apache-2.0 License (https://github.com/grpc/grpc-dotnet)
- **Google.Protobuf** — BSD-3-Clause License (https://github.com/protocolbuffers/protobuf)
- **xUnit / Microsoft.NET.Test.Sdk** — Apache-2.0 / MIT Licenses

---

## 3. Fonts & Installer

- **Vazirmatn** (Persian & Arabic typography) — SIL Open Font License 1.1 (OFL-1.1) (https://github.com/rastikerdar/vazirmatn)
- **Inter** (Latin UI typography) — SIL Open Font License 1.1 (OFL-1.1)
- **Inno Setup** (Windows installer compiler) — Inno Setup License (https://jrsoftware.org/isinfo.php)
