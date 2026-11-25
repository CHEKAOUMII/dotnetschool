# Shared PDF workflow — implementation checklist

Updated 2026-11-13. Overview/Goals and Technical Plan were approved; this does not claim approval of every draft section. The owner explicitly moved native UI verification and clean offline installation verification to **pre-release**, authorizing local feature wiring. These checks have not passed and release is not authorized.

## Embedded presentation update (2026-11-14)

- [x] Replace the floating PDF window with a shared `PdfPreviewView` in the shell. Preserve the source page instance; use «إغلاق المعاينة والعودة إلى اللائحة». Keep the Pencil2 theme and treat the reference screenshot as inspiration only.
- [x] Return closes the session; accepted navigation/year/cycle switches close it after the dirty guard. Retain C1 ownership during cleanup and retain immutable bytes during the active preview.
- [x] Verify actual shell hosting, no second window, source-view/search/scroll restoration, retained saves/ranges, failure retry, late generation and close-before-Loaded through the production integration harness.
- [x] Run 117 targeted tests using xUnit's supported in-process runner after VSTest parent-process monitoring was denied: 115 passed, two existing Dashboard architecture/design failures, zero skipped. The additional full-App attempt timed out; it is not a current full-suite pass.
- [x] Fresh final isolated builds after the owner confirmed institution-branding work complete: zero warnings/errors. Rebuilt local win-x64 package and rechecked native x64 loaders, five embedded fonts and notices.
- [x] Verify seal variants through the actual production viewer: release the previous group/streams before regeneration; visible retry with the same new bytes after a crash; matching saved bytes with seal on/off; close during generation discards the late variant. Structural/raster checks verified the captured year and seal image presence.

The original local implementation checklist below is the historical separate-window checkpoint; its presentation/navigation bullets are superseded by this update.

## Local implementation

- [x] Record CHEKAOUMI's individual Community-license eligibility self-certification; keep bundled notices.
- [x] Add shared singleton admission/session/viewer/save ownership under Common/Documents without enabling IReportRenderer or Reports navigation.
- [x] Own one non-modal shell window across preparing, ready, saving, errors and closing. A second request activates the retained document with occupied-slot guidance, or reports Closing.
- [x] Complete source commands on accepted ownership. Page cancellation/disposal after acceptance cannot terminate the preview. Session-owner changes hide and close it; ordinary filter/year/cycle changes leave the snapshot intact.
- [x] Detect/init Evergreen before generation; generate once with QuestPDF 2026.9.1; retain one byte array; serve read-only streams through WebView2 1.0.4314.35 resource interception. No preview PDF file/server/image-gallery fallback.
- [x] Fresh LOCAL browser data, ownership records and exclusive cross-instance leases; process-exit gate and verified bounded cleanup. Retry does not start a new environment until the old one is released.
- [x] App-owned Save dialog and overwrite confirmation, sibling create-new stage, flushed/closed bytes, non-overwrite move or confirmed replacement. Preserve existing targets on races/failures and preserve commit success across cancellation. Journal deferred stage cleanup.
- [x] Copy all filtered student values, context, document year and capture time; six columns; fixed A4 portrait.
- [x] Copy all filtered teacher values, effective subjects, review scope/context and document year; subject groups with repeated headings, eight columns/signature; fixed A4 landscape.
- [x] Copy teacher/class/room/redistribution timetable activities, selections, draft/clash/track/summary context; fixed A4 landscape; valid empty grids and header-only redistribution.
- [x] PDF commands/buttons beside existing Print actions. Existing WPF printing and timetable XML/CSV/JSON remain independent.
- [x] Guard errors at the new content-bearing generation/viewer/save boundary; log stage/type/HResult rather than exception contents or document identifiers.
- [x] Numerical guards: 2,000 input items, 400,000 copied text characters, 64 MiB generated PDF, 128 retained response streams; no truncation. Viewer release waits 10 seconds per attempt, shell wait 15 seconds, cleanup passes inspect at most 20 candidates.
- [x] Add a repeatable x64 packaging script that verifies and includes the Microsoft standalone installer plus font/QuestPDF notices.

## Completed local verification

- [x] App and integration builds, zero warnings/errors; self-contained win-x64 publication and native x64 loader inspection.
- [x] 66 focused tests passed after the final production edits; real filesystem storage/range/lease checks and feature snapshot/command checks.
- [x] Actual production roster/timetable generation, retained-byte save equality, actual browser range/repeat consumption, single-session/page-cancellation/late-generation behavior, browser crash/retry, owner closure and cross-instance app-crash cleanup.
- [x] Generate and raster-inspect synthetic Arabic samples, including continuation pages, all four timetable layouts, repeated teacher subject headings, conflicts/tracks and empty outputs. Sampled pages were inspected; exhaustive manual all-page inspection is not claimed.
- [x] Run clean-code-guard/test-guard review; remove a test that merely rechecked ImmutableArray semantics. No weakening of the pre-existing Dashboard/theming failures.
- [x] Run the full App test project: 1,270 executed at that checkpoint, 1,267 passed, three failures in pre-existing Dashboard/theming expectations. One trivial test was subsequently removed; focused final results are separate.

## Pre-release / unresolved verification

- [ ] Native UI: all pages, Arabic search/selection, zoom, keyboard/context menu/download restrictions, picker/overwrite UX, save/close/shutdown races through actual UI.
- [ ] Clean Windows machine without Runtime: normal app/printing unaffected, networking disabled, standalone install, preview retry, supported OS matrix.
- [ ] Ordinary EXE launch: the integration apphost still encounters UnauthorizedAccessException on this agent surface; the explicit dotnet DLL host passes. Earlier isolated QuestPDF apphost initialization also failed at temporary-path access. No security/ACL changes or alternative architecture were introduced. The actual application EXE was not opened against the user's database.
- [ ] Low-disk and real denied-access save scenarios; damaged-PDF/renderer usability acceptance. Navigation/resource success is the implemented public readiness signal, not proof of every internal PDF-renderer state.
- [ ] Broader hardware memory/input responsiveness and complete OS/runtime release coverage; reported browser working-set sums include shared pages, and per-process peak sums are not a simultaneous group peak.

See feasibility_results.md for commands and limits of the evidence. Pre-existing Dashboard/theme/test/review work was preserved. No commit, stage, push, deployment or shell worktree was created.
