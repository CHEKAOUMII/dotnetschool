# Shared PDF integration — verification results

Updated 2026-11-13. **Local feature wiring is implemented. Release acceptance remains open.** The owner explicitly moved native UI and clean offline-install verification to pre-release and authorized local wiring. This supersedes the older pre-wiring timing for those checks; it does not mark them passed or approve every draft section.

**Presentation update, 2026-11-14:** The owner subsequently approved embedded preview and «إغلاق المعاينة والعودة إلى اللائحة», with the supplied other-app screenshot used only for inspiration. `PdfPreviewView` now occupies the main shell content area, preserving the hidden source view; Return closes the session. After institution-branding work completed, fresh integrated builds and x64 packaging passed. Actual viewer checks include seal regeneration, crash/retry and late-result cancellation; 115 of 117 focused tests passed with two existing Dashboard failures. See `inline-preview-results.md` for current results and release limits. The separate-window observations below describe the earlier implementation checkpoint, not the current presentation.

## Implementation and scope

Student lists, teacher lists and teacher/class/room/redistribution timetables now provide typed immutable content to one shared owned non-modal preview session. Generation, memory-resource delivery, profile ownership, error handling and failure-safe saving live under `dotnet/src/Pencil2.App/Common/Documents`. Existing Print paths and timetable XML/CSV/JSON remain separate. IReportRenderer remains unavailable; Reports navigation was not enabled.

The preview owns cancellation after admission, retains one generated PDF, and saves those same bytes. Its intercepted app-owned HTTPS resource serves independent read-only retained slices. It creates no preview PDF file, server or image gallery. Browser data and library engine temporary storage are distinct from a disk-free promise. A second request activates the existing document with guidance, or reports Closing. Generation/viewer/save errors log stage, exception type and HResult rather than document contents or raw exception messages.

Source pages snapshot all filtered rows, loaded document year, context and capture time. Student output is A4 portrait; teacher and all timetable kinds are A4 landscape. Bundled Arabic fonts and white paper colors are independent of the live theme. Teacher groups/signature, timetable tracks/clashes/summaries, copied redistribution choices, drafts, empty grids and header-only redistribution are implemented. Dense timetable tracks repeat the day on continuation rows and keep each activity cell together.

## Reproducible local commands

Run from the repository root:

The no-restore build assumes restored .NET dependencies; on a clean checkout, omit `--no-restore` for the first build. The read-only raster check requires Python packages `pypdf`, `pypdfium2` and `Pillow` (`python -m pip install pypdf pypdfium2 Pillow`).

```powershell
dotnet build .scratch/shared-document-output/integration/DocumentOutputIntegrationProof.csproj --no-restore --nologo
dotnet .scratch/shared-document-output/integration/bin/Debug/net10.0-windows/DocumentOutputIntegrationProof.dll --long-viewer
python .scratch/shared-document-output/integration/render_check.py
pwsh -File dotnet/package-win-x64.ps1 -WebView2InstallerPath .scratch/shared-document-output/proof/dependencies/MicrosoftEdgeWebView2RuntimeInstallerX64.exe -OutputDirectory .scratch/shared-document-output/published-app
```

The synthetic integration program references the **production** App assembly and does not open the application database. `--viewer-only` skips generation benchmarks; `--long-viewer` previews the 398,080-character roster. It terminates only its own verified test browser and its own spawned crash-test child. Its PDFs/captures/logs are development evidence under ignored `integration/bin`; generated PDF files there are explicit synthetic save tests, not a production preview-file fallback. `verification-metrics.json` preserves the latest recorded metrics outside build output.

## Environment and passed checks

Latest run: Windows NT 10.0.26300 x64, SDK 10.0.404, explicit host .NET 10.0.15, QuestPDF 2026.9.1, WebView2 SDK 1.0.4314.35, Evergreen 157.0.4341.46. Earlier proof runs used .NET 10.0.14. Community-license owner self-certification is recorded separately in `license_basis.md`.

- Builds passed with zero warnings/errors. The existing self-contained win-x64 ReadyToRun profile published successfully. Published WebView2Loader.dll and QuestPdfSkia.dll have PE machine 0x8664. All five Arabic font TTF resources were read from the published Pencil2.UI assembly.
- **66 focused tests passed, zero failed**, covering real filesystem save/race/lock/cancellation/staging cleanup, retained slices, range parsing, profile leases/unknown roots, copied feature snapshots, all filtered list commands and relevant async architecture checks. The final test report is `dotnet/tests/Pencil2.App.Tests/TestResults/document-output-focused.trx`.
- A full App.Tests checkpoint executed 1,270 tests: 1,267 passed and three failed. Failures were DashboardViewModel direct command construction, DashboardView XAML design rules, and a ThemeManager expected-light-color mismatch (#FFFFFEFB versus #FFFFFFFF). These are outside the PDF changes. Their files/expectations were not changed to hide failures. One redundant immutable-array test was subsequently removed; that historical total is not the current test count.
- The actual shared service accepted ownership immediately, preserved the first document on another request during preparation, survived cancellation of the source page token, and saved bytes with the same SHA-256 as retained output.
- Three **actual browser fetches** through the production intercepted resource consumed bounded, suffix and open-ended ranges with 206 status and hashes equal to the retained slices. A subsequent full navigation succeeded. The integrated PDF renderer itself normally requested full GETs; this does not claim it spontaneously issued those range requests. An initial attempt to inspect a PDF navigation with GetContentAsync returned the browser's wrapper content rather than the raw PDF; that was rejected as range evidence and replaced by actual fetch/hash checks.
- Terminating the exact browser PID returned by the dedicated environment disabled Save and preserved retained bytes. Retry released that group before creating a fresh environment and reused the same retained object. Dead-browser COM event-removal exceptions are handled only on confirmed failure/exit paths; process release remains independently gated.
- Changing authenticated owner hid and closed the old document. A blocked generator kept admission Closing; its late result was discarded and generated only once. Browser-exit events can precede process disappearance, so closure keeps the document hidden and retries the verified release gate.
- A separate live integration process retained its exclusive profile lease during cleanup. After terminating only that owned test process, its browser group exited and the verified stale profile was removed. Normal release and cleanup preserved the exported PDF. Malformed/unrecognized/locked profiles are skipped by focused tests and ownership rules.

## Layout and operating limits

The production templates generated 25/150/2,000-student rosters, 120/2,000-teacher rosters, a 398,080-character roster, all four timetable kinds, a dense 96-activity multi-track grid, and valid empty outputs. Structural checks verified fixed A4 sizes and all 2,000 student identifiers. Samples were rendered with PDFium and inspected: student continuation/last pages, teacher subject-heading continuation and group transitions, all timetable kinds, all dense-grid/redistribution pages, empty grids and header-only redistribution. This is sampled visual evidence, not exhaustive manual inspection of every roster page or integrated-viewer interaction.

The near-cap roster is 223 pages and approximately 1.4 MB. It opened through the production viewer, passed repeat/range checks, retained-byte saving, browser failure/retry and closure. Representative final generation-and-save measurements are in `verification-metrics.json`; a 25 ms DispatcherTimer continued to tick during long background generation. These are single-machine samples, not latency guarantees or exhaustive peak-memory tests.

For one recorded 223-page viewer sample, Environment.GetProcessInfos identified seven owned browser processes: approximately 501 MiB summed working set and 298 MiB private bytes. The app peak working set was approximately 211 MiB. Browser working sets include shared pages; the approximately 511 MiB sum of per-process historical working-set peaks is **not** a simultaneous unique group peak. This warrants a conservative single-session policy and pre-generation bounds, not a claim of low memory use.

Implemented numeric guards are 2,000 copied input items, 400,000 copied text characters, 64 MiB generated PDF, and 128 retained response streams. Limits reject rather than truncate. These are application caps supported by representative samples, not a guarantee that arbitrary pathological strings or every timetable at the cap will lay out. Browser-release waits are 10 seconds per attempt, shell waiting is bounded to 15 seconds, and cleanup passes inspect at most 20 candidates. A still-live group keeps admission Closing; it never enables another environment as a timeout fallback. Old synthetic proof normal close/cleanup samples were 425–491 ms, with an earlier sample around 6.6 seconds; those are not new production shutdown guarantees.

## Release materials and outstanding gates

`dotnet/package-win-x64.ps1` successfully prepared the local package with the verified Microsoft standalone installer, dependency manifest, QuestPDF license and Arabic-font OFL notice. Its source/hash/signature are recorded in `offline-runtime-materials.md` and `dotnet/release/webview2-x64.json`. The installer was not executed; no shared Runtime was changed. The wrapper version is not the unverified payload Runtime version.

**Ordinary EXE launch remains unresolved on this agent surface.** The same integration assembly succeeds through `dotnet ...dll`; its apphost EXE currently reports UnauthorizedAccessException during runtime/profile initialization and does not reach Ready. Earlier isolated apphost runs also failed QuestPDF temporary-path initialization, while the explicit DLL host succeeded. These observations do not establish the underlying security/launch cause. No ACL/security setting was altered, and the actual application EXE was not opened against the user's database. A successful publish alone does not close this release blocker.

Before release, still required:

- Ordinary EXE behavior on supported normal-user Windows installations; missing Runtime detection before generation; offline standalone installation and preview retry on a clean machine. Existing application/physical printing must remain usable without the Runtime.
- Native UI coverage of all pages, Arabic search/selection, zoom, keyboard/context-menu/download restrictions, app picker/overwrite confirmation and UI save/close/shutdown races. Native inventory became accessible on 2026-11-14, but launching the isolated synthetic app through that native launcher timed out and no target window appeared. The user's running application was left untouched. Toolbar restrictions and event/key handlers are configured, not claimed manually verified.
- Renderer usability/error acceptance, including corrupt/failed PDF rendering. Production Ready currently requires successful main navigation and resource delivery with no reported process failure; that is a public API signal, not proof of every internal PDF-renderer state.
- Real low-disk/denied-access saves, complete hardware/OS/runtime resource coverage, and any pathological document cases outside the representative samples. Stage/race/lock/cancellation tests do not replace a physically exhausted volume test.

No architecture fallback, commit, push, deployment or worktree was introduced. Pre-existing Dashboard/theme/test/review changes were preserved.


