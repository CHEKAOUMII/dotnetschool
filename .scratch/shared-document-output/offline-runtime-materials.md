# Offline Evergreen dependency material

Verified 2026-11-13. This records the downloaded dependency, not a completed installation test.

- File: `proof/dependencies/MicrosoftEdgeWebView2RuntimeInstallerX64.exe`.
- Source: [Microsoft WebView2 download page](https://developer.microsoft.com/en-us/microsoft-edge/webview2), Evergreen Standalone Installer, x64. Official redirect: `https://go.microsoft.com/fwlink/?LinkId=2124701`.
- Download length: **214,990,032 bytes**, matching the HTTP response.
- SHA-256: `1BE9D2926954D99DD62653A22EFE813160FE0C40F1E422B44E6AAF5473F68EEC`.
- Authenticode: **Valid**, signer Microsoft Corporation.
- Signing-certificate thumbprint: `4028CAD637509D4744B17EC5B42AED8D7A31E6AF`.
- Installer wrapper FileVersion/ProductVersion: **1.3.315.17**. This is not asserted to be the embedded Runtime version.

The installed Runtime used in the proof is **157.0.4341.46**, independently detected with WebView2. The downloaded installer has not been executed, and its embedded Runtime version and compatibility with that tested baseline remain to be established. Do not infer the payload version from its wrapper FileVersion.

For a clean offline Windows test machine, [Microsoft's documented standalone installation workflow](https://learn.microsoft.com/en-us/microsoft-edge/webview2/concepts/distribution) uses `MicrosoftEdgeWebView2RuntimeInstallerX64.exe /silent /install`, followed by runtime detection and another preview attempt. Actual absent-runtime, offline installation, and preview retry have not been tested here. The existing shared Runtime has not been removed or changed.

Both framework-dependent and self-contained proof publish commands completed for win-x64. The published `WebView2Loader.dll` and `QuestPdfSkia.dll` in the self-contained output have verified PE machine **0x8664 (x64)**. The framework-dependent published DLL completed its viewer cycles with embedded Arabic fonts. Published EXE default-temp access remains an independent unresolved launch issue; this material does not mark deployment acceptance passed.
