# Embedded PDF preview — 2026-11-14

The user accepted «إغلاق المعاينة والعودة إلى اللائحة» and the embedded-preview proposal, then clarified that the other application's screenshot is inspiration only. The existing Pencil2 theme, typography and navigation identity remain in use; no other application layout, branding or data was copied.

## Implemented

- `PdfPreviewView` replaces the independent `PdfPreviewWindow` with one shared UserControl inside ShellWindow's content area. The header shows the captured document title, document year, context, capture time, optional row count and draft status. Save and Return remain clearly separated actions.
- `IDocumentPreviewPresentation` exposes the shared session to the shell. The output and presentation interfaces resolve to the same singleton. Startup explicitly passes that presentation object to ShellViewModel.
- The original page remains attached and collapsed while preview is visible. Returning reveals the same view instead of recreating a page or replaying navigation. Its filters, search, paging, selection and scroll state therefore remain owned by the original page.
- Return starts closing, restores the page immediately and retains the C1 slot until generation, saving and browser release finish. There is no hidden Ready session. Closing before the control loads cancels its loading wait without creating a browser environment.
- Successful navigation or an accepted school-year/cycle switch closes preview. Rejected dirty-page navigation leaves preview intact. Opening a preview itself does not run the leave-page guard or discard a timetable draft.
- The file picker and overwrite dialog use the main shell as owner. Generation, retained bytes, the intercepted resource and safe save writer remain shared. The existing physical print action is still separate; the student button now says «طباعة».
- The completed institution-branding work adds an explicit seal choice when the captured snapshot contains a seal. Each change withdraws the old output, releases its browser group and response streams, then generates the selected variant. Saving and viewer retry reuse that variant's retained bytes. A failed variant cannot save the previous selection's PDF.

## Verification

The normal Debug output was locked by the user's running Pencil2.App. It was not terminated. Builds and tests use this isolated output location:

```powershell
dotnet build .scratch/shared-document-output/integration/DocumentOutputIntegrationProof.csproj -p:ArtifactsPath=D:/Projects/dotnetschool/.scratch/shared-document-output/inline-build --nologo
dotnet .scratch/shared-document-output/inline-build/bin/DocumentOutputIntegrationProof/debug/DocumentOutputIntegrationProof.dll --viewer-only
```

After the owner confirmed that institution-branding work had completed, both isolated builds passed with zero warnings/errors against the integrated checkout. The actual ShellWindow and production PDF view passed: no second WPF window; the source view remained attached; page-token cancellation after ownership; retained-byte save equality; actual 206 browser range/hash checks and full repeat load; browser crash/retry with the same output; Return restoring the same search and nonzero scroll offset; a new document after closure; owner change; late generation; early close before Loaded; cross-instance lease protection and crash cleanup.

The new seal lifecycle check initially exposed a transient release gate: BrowserProcessExited arrived before the recorded process disappeared, preventing regeneration from starting. Restart now uses the same verified-release retry loop as closure, with cancellation available for regeneration. The subsequent complete run passed: old profile removal before new generation, browser crash during blocked seal generation, retry restoring a visible viewer with the same new output, byte-identical saves with seal on/off, exactly one composition per selected variant, and Return during seal generation suppressing its late result. PDF structure checks confirmed portrait A4, the captured 2024/2025 year, exactly one seal image when enabled and zero when disabled. Both variants were rasterized and inspected.

The synthetic harness can render WPF chrome into `inline-shell-chrome.png` and captures the actual PDF separately using WebView2's public capture API. WPF RenderTargetBitmap does not capture the native browser surface; its blank central area is not evidence of a blank PDF. These development artifacts are not a production image-gallery preview.

VSTest aborted before test execution because its parent-process exit callback received Win32 Access Denied. Direct invocation and an explicit dotnet host setting did not resolve that environment issue. The same tests were run through xUnit 2.9.3's supported AssemblyRunner, without modifying assertions or the production test runner:

```powershell
dotnet build .scratch/shared-document-output/test-runner/InlinePreviewTests.csproj -p:ArtifactsPath=D:/Projects/dotnetschool/.scratch/shared-document-output/inline-build --nologo
dotnet .scratch/shared-document-output/inline-build/bin/InlinePreviewTests/debug/InlinePreviewTests.dll
```

The final focused run included the six new institution-branding tests and ran **117 tests: 115 passed, two failed, zero skipped** (4.887 seconds). All four new dirty-navigation/year-switch cases passed. The failures are the existing Dashboard direct-command and Dashboard XAML design-rule failures. They were retained. `inline-preview-test-results.json` preserves the current result outside build output. An additional full-App assembly attempt did not complete within the scratch runner's five-minute limit and ended with its busy-runner disposal error; it supplies no new full-suite result. The runner now reports timeout explicitly instead of disposing while busy. The public runner API is documented in [xUnit's own source](https://github.com/xunit/xunit/blob/v2-2.9.3/src/xunit.runner.utility/Runners/AssemblyRunner.cs).

## Current build and release limits

The earlier concurrent identity-build failures are resolved. The latest whole-checkout dependency builds and local self-contained win-x64 package completed successfully after the embedded-preview and seal-lifecycle changes. The package contains the verified offline installer, QuestPDF/font notices, x64 WebView2Loader.dll and QuestPdfSkia.dll (PE machine 0x8664), and all five embedded Arabic TTF resources. The installer was not executed. The user's running Debug application was left open; the new code was exercised through isolated synthetic hosts without opening the user's database.

Native Computer Use inventory is now accessible. Launching the isolated synthetic app through its native launcher timed out, and no target window appeared in the returned inventory. The user's actual running application was left untouched. Full interactive keyboard/search/picker/overwrite coverage, ordinary executable deployment and clean offline Runtime installation remain pre-release gates; API integration success is not a claim that they passed.
