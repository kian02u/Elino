# Licensing & Upstream Obligations

## License Summary

1. **Elino C# / Avalonia Desktop Source Code**: Licensed under the **MIT License** (`LICENSE`).
2. **XTLS/Xray-core (`xray.exe`)**: Licensed under **MPL-2.0**.
   - Source code: https://github.com/XTLS/Xray-core
3. **SagerNet/sing-box (`sing-box.exe`)**: Licensed under **GPL-3.0-or-later** with upstream additional notices.
   - Source code: https://github.com/SagerNet/sing-box

## Important Compliance Rule for Distributors

Running an external GPL-3.0 binary over CLI/HTTP does **not** automatically excuse GPL-3.0 source obligations if you distribute `sing-box.exe` inside your installer (`Elino-Setup.exe`) or portable ZIP (`Elino-Portable.zip`).

Therefore, any public or commercial distribution of Elino packages containing `sing-box.exe` must:
1. Include the complete GPL-3.0 license text and `THIRD-PARTY-NOTICES.md` alongside the installer and portable archive.
2. Provide or make available the exact corresponding source code for the distributed `sing-box` version (e.g., `sing-box v1.14.7` source tarball) in the release artifacts or a written offer compliant with GPLv3 Section 6.
3. Alternatively, users may download core binaries directly from upstream GitHub releases via Elino's in-app **Core Management** page, which verifies upstream SHA-256 digests automatically.
