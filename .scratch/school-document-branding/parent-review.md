# Code review: School identity and document branding

Date: 2026-11-14. Reviewed Gemini's implementation against the accepted plan, existing source, and the captured state before delegation. Findings below describe the initial implementation and the corrections applied during parent review.

## Summary

Implemented and reviewed: independent ministry and institution logos, institution seal, database persistence, image controls and draft preview, and branding across both document batches. Five substantive findings were corrected, plus a hardcoded preview-year fallback. The final Release solution builds with zero warnings and errors; 275 relevant tests pass. Three unrelated existing checks still fail as detailed below.

## Critical findings

- **Corrupt legacy images could be deleted by an unrelated text save — fixed.** Loading an invalid image cleared the draft field; a subsequent text edit saved the empty field over the original image. The draft now retains the original bytes and error state until explicit removal/replacement. Saving unchanged legacy assets preserves them, while new replacements require full image normalization. PDF rendering also omits images with invalid pixel content instead of failing the whole document. Evidence: [load logic](D:/Projects/dotnetschool/dotnet/src/Pencil2.App/Settings/SchoolIdentityViewModel.cs:570), [save validation](D:/Projects/dotnetschool/dotnet/src/Pencil2.Application/SettingsMin/SchoolIdentityService.cs:116), [PDF image validation](D:/Projects/dotnetschool/dotnet/src/Pencil2.App/Common/Documents/PdfDocumentTheme.cs:236).

- **Full image decoding could be bypassed by constructing the application service without a normalizer — fixed.** The normalizer dependency was optional, allowing header-only image checks on a write path. It is now required; application-layer authorization still precedes writes. Unchanged legacy data is intentionally preserved so corrupted historical assets do not block unrelated text edits. Evidence: [service constructor](D:/Projects/dotnetschool/dotnet/src/Pencil2.Application/SettingsMin/SchoolIdentityService.cs:55).

## Important findings

- **A valid compressed JPEG could become unsavable after conversion — fixed.** Converting an accepted JPEG to PNG could exceed the same 2 MiB decoder limit used during save, reload, and document capture. Normalization now reduces the image proportionally when necessary until the PNG fits; smaller assets retain their dimensions. Transparency is preserved. A regression test uses a deterministic 1600×800 noisy JPEG and checks selection, persistence, reload, aspect ratio, and snapshot availability. Evidence: [normalization](D:/Projects/dotnetschool/dotnet/src/Pencil2.App/Settings/WpfSchoolIdentityImageService.cs:99).

- **List PDF preview ignored the page's seal selection — fixed.** Student and teacher PDF entry points hardcoded the choice to false even when print used the selected value. Both now copy the page selection into the immutable PDF snapshot and metadata. Existing roster/year snapshot tests now assert this behavior. Evidence: [students](D:/Projects/dotnetschool/dotnet/src/Pencil2.App/Students/StudentsListViewModel.cs:586), [teachers](D:/Projects/dotnetschool/dotnet/src/Pencil2.App/Teachers/TeachersViewModel.cs:742).

- **A failed seal regeneration could leave the old PDF available under the new checkbox selection — fixed.** Regeneration now clears the old retained output and hides the old viewer before generation; the new output must be ready before saving. The seal control is disabled during initial preparation and saving, and the retained document is released on close. Evidence: [preview lifecycle](D:/Projects/dotnetschool/dotnet/src/Pencil2.App/Common/Documents/PdfPreviewView.xaml.cs:77). This branch was reviewed in source; native WebView2 interaction and failure injection were not exercised interactively.

## Nits

- Removed the hardcoded `2025/2026` fallback from the settings draft preview. An absent identity year no longer invents an old year. Actual report years continue to come from their captured data.
- Restricted image-decoding recovery to relevant format, I/O, argument, WIC/COM and state errors rather than swallowing every exception.

## What's good

- Ministry logo and legacy institution logo remain independent. Legacy seal and signature keys retain their meanings, and no schema migration was added.
- Branding snapshots use immutable image arrays and copied text. Existing profile issuance flow and document school-year boundaries remain intact.
- Shared FlowDocument and QuestPDF layout places the seal at the end of the content, independently of page numbering.
- Real encrypted database backup/restore and legacy database import are covered by integration tests.

## Independent verification

| Check | Result |
| --- | --- |
| `dotnet build dotnet/Pencil2.sln --no-restore -c Release` | Passed; 0 warnings, 0 errors |
| Application tests filtered to `Settings` | 47 passed |
| Infrastructure tests filtered to `SchoolIdentityPersistenceAndCompatibilityTests` | 2 passed; includes actual backup/restore and legacy import |
| App tests filtered to identity, branding, PDF, print, view smoke, student-list and teacher-list ViewModels | 226 passed, 0 failed, 0 skipped |
| Architecture/design checks plus the previously reported theme and mouse-capture cases | 17 passed, 3 failed outside this feature |
| `git diff --check` | Passed |

App verification results: [feature and output checks](D:/Projects/dotnetschool/.scratch/school-document-branding/test-results/branding-parent-review.trx) and [architecture/theme recheck](D:/Projects/dotnetschool/.scratch/school-document-branding/test-results/known-failures-review.trx).

The remaining three failures are:

1. `XamlDesignRulesTests.AppXamlStaysWithinTheDesignRuleAllowlist`: existing Dashboard font-size and spacing violations.
2. `MvvmArchitectureTests.NoDirectToolkitCommandConstruction`: existing eight direct command constructions in DashboardViewModel.
3. `ThemeManagerTests.ApplyInsertsThePersistedDarkThemeAndSwapsBackToLight`: existing light-background expectation mismatch.

DashboardViewModel, DashboardView and theme tokens match their pre-delegation snapshots. The fourth failure reported by Gemini, `TimetableParentReviewTests.PressedLessonCapturesMouseUntilReleaseForFastDrags`, passed in the independent recheck. No unrelated tests were disabled or weakened.

### Visual checks and limits

- Rendered the actual QuestPDF student-list template with long Arabic institution/hierarchy names, both logos, and a seal at 30% and 250%. The 80-row document spans three pages. Inspected the first and final pages at 250%; the seal appears in the final approval block, with separate page numbers and the historical year `2023/2024`.
- Rendered and inspected the shared FlowDocument preview at 250%. The two logos, long Arabic text, date, director name and seal remain within the page.
- A repeatable local harness is retained at [VisualReview.csproj](D:/Projects/dotnetschool/.scratch/school-document-branding/visual-review/VisualReview.csproj). The sample circles are synthetic QA assets, not actual official logos.
- No native file dialog interaction, actual printer spooling, or interactive WebView2 save/toggle failure injection was performed. Automated verification covers normalization, persistence, document construction, PDF generation and existing output/issuance tests.

## Self-check coverage

- [x] Walked Section A (naming & functions), prioritizing behavioral defects.
- [x] Walked Section B (comments & formatting).
- [x] Walked Section C (SOLID and application/UI boundaries).
- [x] Walked Section D (DRY/KISS/YAGNI and existing output integration).
- [x] Walked Section E (AI failure modes, real writes, image failures, snapshot and seal consistency).
- [x] Reviewed new/updated tests against test-guard; preserved production regressions and used real persistence for infrastructure checks.
