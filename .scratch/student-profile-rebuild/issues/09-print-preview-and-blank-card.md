# 09 Print preview and blank tracking card

Status: resolved
Blocked by: 07
Spec: ../spec.md §7 (9)

## What

Add `StudentProfile/StudentProfilePrintService.cs` (`IStudentProfilePrintService`)
on the FlowDocument + `PrintDialog` pattern of
`Students/StudentListPrintService.cs`: RTL, A4, IBM Plex Sans Arabic,
`ThemeBrushes`, and the letterhead from `ISchoolIdentityStore`. Register it in
`AppComposition`.

- Full profile (port of `buildStudentPrintSheet`, lines 4418–4478): header,
  personal info, quick stats, grades summary, absence summary, each filled
  panel shown as label/value rows (empty fields skipped), the guidance
  summary and the risk section. Long panels must not split across pages
  badly (`_spMarkTallPanelsForFlow`).
- Blank tracking card (port of `buildBlankTrackingSheet`, lines 4864 on):
  the same sections with empty boxes, radio circles and lines to fill by
  hand. Identity is filled in when a student is loaded.
- Both open a print preview window before printing.

## Acceptance

- Tests build the FlowDocument for a seeded profile and for the blank card,
  and assert the section count and that no sensitive notes appear when
  their tab is hidden (ties to ticket 10).
- Manual print to PDF matches the prototype's sections.

## Comments

- Review follow-up: printing uses the printer's printable dimensions and
  restores the preview's A4 dimensions afterward. The blank card includes
  risk axes, and printed scale values use the shared field-catalog labels.
  The Release build and full suite passed (2812 tests); interactive PDF and
  physical-printer checks remain unverified because desktop window listing
  timed out after reconnecting.

## Answer

- Added `Pencil2.App/StudentProfile/StudentProfilePrintService.cs`; updated `StudentProfileViewModel.cs`, `Pencil2.App/Services/AppComposition.cs`, and `Pencil2.UI/Themes/Colors.Light.xaml` and `Colors.Dark.xaml` for print commands, letterhead, preview and paper-safe colors. The synthetic `.scratch/student-profile-rebuild/uitest-harness/Program.cs` was updated for a preview attempt.
- Added `StudentProfilePrintServiceTests.cs` for seeded and blank document sections, hidden sensitive notes and long-note pagination; extended `StudentProfileViewModelTests.cs` to cover both print commands.
- Release build passed without warnings; the final full Release suite passed:
  53 domain, 1405 application, 604 infrastructure and 748 app tests.
- Manual printing to PDF and visual comparison with the prototype remain unverified. The computer-control runtime failed to initialize, and the later `.uitest/snap.ps1` attempt was blocked when antivirus rejected `a11y.psm1`; no bypass was attempted.
