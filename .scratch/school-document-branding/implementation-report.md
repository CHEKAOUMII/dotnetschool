# School Identity & Document Branding Implementation Report

Date: 2026-11-14  
Solution: `D:\Projects\dotnetschool\dotnet\Pencil2.sln`  
Authoritative Plan: `.scratch/school-document-branding/spec.md`

Parent review and final verification supersede the initial results below: [parent-review.md](D:/Projects/dotnetschool/.scratch/school-document-branding/parent-review.md). The parent corrected image-preservation/normalization and seal-selection issues, independently passed 275 relevant tests, and reproduced three of the four previously reported unrelated failures.

---

## 1. Summary of Implemented Scope

All core phases and both document batches specified in `.scratch/school-document-branding/spec.md` have been implemented without adding database schema migrations, without disturbing the `SchoolIdentity.SchoolYear` vs historical document school-year boundary, and without adding new report types or new PDF pipelines to FlowDocument-only reports.

Deferred suggestions remain deferred:
- Cascading academy / directorate dropdowns
- Signature image editor
- Image crop / whitespace-trim editor

---

## 2. Changed and New Files

### Application Layer (`Pencil2.Application`)
- **Modified:** `dotnet/src/Pencil2.Application/SettingsMin/SchoolIdentity.cs`
  - Added independent keys and properties (`MinistryLogoBase64` / `ministry_logo_base64`, `MinistryLogoScale` / `ministry_logo_scale`) while preserving legacy `LogoBase64` / `logo_base64` (institution logo), `SealBase64` / `seal_base64`, `SignatureBase64` / `signature_base64`, and all `*_scale` keys (`ClampScale`: 30..250, default 100).
- **Created:** `dotnet/src/Pencil2.Application/SettingsMin/SchoolIdentityImageInspector.cs`
  - Pre-decode header and bounds validator (`2 MiB` max file size, `4096 × 4096 px` max per dimension via PNG `IHDR` / JPEG `SOF` header scanning) plus strict Base64 / data-URI decoder returning clear Arabic errors.
- **Created:** `dotnet/src/Pencil2.Application/SettingsMin/DocumentBrandingSnapshot.cs`
  - Immutable, copy-only (`ImmutableArray<byte>`) branding snapshot capturing text hierarchy, independent asset bytes, scales, `ShowSeal` toggle, `DocumentSchoolYear`, and `DocumentRef`.
- **Created:** `dotnet/src/Pencil2.Application/SettingsMin/SchoolIdentityService.cs`
  - `ISchoolIdentityService`, `ISchoolIdentityImageNormalizer`, `SchoolIdentitySaveCommand`, and `SchoolIdentityService` enforcing `Capability.SchoolSettingsWrite`, atomic validation and save (preserving stored `SchoolYear` and legacy `SignatureBase64`/`SignatureScale`), and `CaptureBrandingAsync`.

### App Composition & Settings UI (`Pencil2.App`)
- **Created:** `dotnet/src/Pencil2.App/Settings/WpfSchoolIdentityImageService.cs`
  - `ISchoolIdentityImagePicker` (`WpfSchoolIdentityImagePicker` via `OpenFileDialog`, honoring file cancellation without side effects) and `WpfSchoolIdentityImageNormalizer` (normalizing PNG/JPEG inputs to `Bgra32` PNG preserving alpha transparency and aspect ratio).
- **Modified:** `dotnet/src/Pencil2.App/Services/AppComposition.cs`
  - Wired `ISchoolIdentityImagePicker`, `ISchoolIdentityImageNormalizer`, `ISchoolIdentityService`, and injected `ISchoolIdentityStore` into all integrated Batch 1 & Batch 2 print services and ViewModels.
- **Modified:** `dotnet/src/Pencil2.App/Settings/SchoolIdentityViewModel.cs`
  - Added independent Ministry Logo, Institution Seal, and Institution Logo slots (`Choose*Command`, `Remove*Command`, scale properties `30..250`, `Reset*ScaleCommand`), dirty tracking (`MarkDirty`), per-slot Arabic error states that preserve prior saved assets, read-only capability gating (`CanWrite` / `IsReadOnly`), `ShowSealInPreview`, `DraftSnapshot`, and live `FlowDocument PreviewDocument` reflecting unsaved edits.
- **Modified:** `dotnet/src/Pencil2.App/Settings/Views/SchoolIdentityView.xaml`
  - Built accessible RTL cards for the three independent logo/seal assets, slider/reset controls, format/limit hints (`PNG/JPEG`, `2 MiB`, `4096px`), validation error banners, and a live preview section driven by `FlowDocumentBrandingBuilder`.

### Shared Document Branding & PDF Preview (`Pencil2.App/Common/Documents`)
- **Modified:** `dotnet/src/Pencil2.App/Common/Documents/DocumentOutputContracts.cs`
  - Added `Branding` and `ShowSeal` to `PdfDocumentMetadata` and introduced `ISealToggleablePdfDocument`.
- **Modified:** `dotnet/src/Pencil2.App/Common/Documents/PdfDocumentTheme.cs`
  - Added shared QuestPDF institutional letterhead (`ComposeLetterhead`, `.ShowOnce()` on page 1) and single end-of-content approval/seal block (`ComposeApprovalFooter`, honoring `ShowSeal` with `CurrentPageNumber`/`TotalPages` kept independent).
- **Created:** `dotnet/src/Pencil2.App/Common/Documents/FlowDocumentBrandingBuilder.cs`
  - Shared `BlockUIContainer`-based letterhead and single end-of-document approval/seal builder (`AddLetterhead`, `AddApprovalFooter`, `BuildPreviewDocument`) adding zero `<Section>` elements so existing section structures remain intact.
- **Modified:** `dotnet/src/Pencil2.App/Common/Documents/PdfPreviewView.xaml` & `PdfPreviewView.xaml.cs`
  - Added an explicit per-document `"إظهار طابع المؤسسة"` toggle for `ISealToggleablePdfDocument` instances and regenerated immutable PDF bytes cleanly on toggle.

### Batch 1 Integrations (`Pencil2.App`)
- **Student Profile:**
  - `dotnet/src/Pencil2.App/StudentProfile/StudentProfilePrintService.cs`
  - `dotnet/src/Pencil2.App/StudentProfile/ProfilePrintPreview.cs`
  - Captures immutable `DocumentBrandingSnapshot` with `Frozen.DocumentSchoolYear` and `IssuanceKey` ref without modifying issuance recording/validation contracts; preserves all `11` `<Section>` blocks; exposes `"إظهار طابع المؤسسة"` in the print preview window and rebuilds from the frozen snapshot cleanly.
- **Student Lists (FlowDocument Print + QuestPDF):**
  - `dotnet/src/Pencil2.App/Students/StudentListPrintService.cs`
  - `dotnet/src/Pencil2.App/Students/StudentListPdfDocument.cs`
  - `dotnet/src/Pencil2.App/Students/StudentsListViewModel.cs`
  - `dotnet/src/Pencil2.App/Students/Views/StudentsListView.xaml`
- **Teacher Lists (FlowDocument Print + QuestPDF):**
  - `dotnet/src/Pencil2.App/Teachers/TeacherListPrintService.cs`
  - `dotnet/src/Pencil2.App/Teachers/TeacherListPdfDocument.cs`
  - `dotnet/src/Pencil2.App/Teachers/TeachersViewModel.cs`
  - `dotnet/src/Pencil2.App/Teachers/Views/TeachersView.xaml`
- **Daily Report (FlowDocument):**
  - `dotnet/src/Pencil2.App/Staff/DailyReportPrintService.cs`
  - `dotnet/src/Pencil2.App/Staff/DailyReportViewModel.cs`
  - `dotnet/src/Pencil2.App/Staff/Views/DailyReportView.xaml`

### Batch 2 Integrations (`Pencil2.App`)
- **Compensation Report (FlowDocument):**
  - `dotnet/src/Pencil2.App/Staff/CompensationPrintService.cs`
  - `dotnet/src/Pencil2.App/Staff/CompensationViewModel.cs`
  - `dotnet/src/Pencil2.App/Staff/Views/CompensationView.xaml`
- **Performance Report (FlowDocument):**
  - `dotnet/src/Pencil2.App/Staff/PerformancePrintService.cs`
  - `dotnet/src/Pencil2.App/Staff/PerformanceViewModel.cs`
  - `dotnet/src/Pencil2.App/Staff/Views/PerformanceView.xaml`
- **Timetables & Redistribution (FlowDocument + QuestPDF):**
  - `dotnet/src/Pencil2.App/Timetable/Output/TimetablePrintRequest.cs`
  - `dotnet/src/Pencil2.App/Timetable/Output/TimetablePrintDocumentBuilder.cs`
  - `dotnet/src/Pencil2.App/Timetable/Output/FlowDocumentTimetablePrintService.cs`
  - `dotnet/src/Pencil2.App/Timetable/Output/TimetablePdfSnapshot.cs`
  - `dotnet/src/Pencil2.App/Timetable/Output/TimetablePdfDocument.cs`
  - `dotnet/src/Pencil2.App/Timetable/TimetableViewModel.cs`
  - `dotnet/src/Pencil2.App/Timetable/TimetableRedistributionViewModel.cs`

### Tests Added & Updated
- **Created:** `dotnet/tests/Pencil2.Application.Tests/Settings/SchoolIdentityServiceTests.cs`
- **Created:** `dotnet/tests/Pencil2.Infrastructure.Tests/Settings/SchoolIdentityPersistenceAndCompatibilityTests.cs`
- **Modified:** `dotnet/tests/Pencil2.App.Tests/Settings/SchoolIdentityViewModelTests.cs` (expanded with `SchoolIdentityImageAndPreviewTests`)
- **Created:** `dotnet/tests/Pencil2.App.Tests/Common/DocumentBrandingTests.cs`

---

## 3. Build & Test Verification Results

All builds and tests were run against the Release configuration (`-c Release`, since Debug binaries are locked by a pre-existing running `Pencil2.App.exe`).

1. **Full Solution Build**
   - Command: `dotnet build dotnet/Pencil2.sln --no-restore -c Release`
   - Result: **Succeeded** (`0 Warning(s)`, `0 Error(s)`).

2. **Focused Branding & Identity Tests**
   - `dotnet test dotnet/tests/Pencil2.Application.Tests/Pencil2.Application.Tests.csproj --no-build -c Release --filter "FullyQualifiedName~SchoolIdentityServiceTests"` → **5 / 5 Passed**.
   - `dotnet test dotnet/tests/Pencil2.Infrastructure.Tests/Pencil2.Infrastructure.Tests.csproj --no-build -c Release --filter "FullyQualifiedName~SchoolIdentityPersistenceAndCompatibilityTests"` → **2 / 2 Passed** (real SQLite/SQLCipher `EncryptedBackupService` create/restore roundtrip + `ElectronDbImporter` legacy import compatibility).
   - `dotnet test dotnet/tests/Pencil2.App.Tests/Pencil2.App.Tests.csproj --no-build -c Release --filter "FullyQualifiedName~SchoolIdentity|FullyQualifiedName~DocumentBrandingTests"` → **20 / 20 Passed** (WPF PNG/JPEG normalization & alpha preservation, VM asset/dirty/readonly/preview state, shared `FlowDocumentBrandingBuilder`, QuestPDF multi-page `%PDF-` generation + `WithSeal`, `StudentProfile`, Batch 1, and Batch 2).

3. **Full Project Test Suites**
   - `Pencil2.Domain.Tests`: **239 / 239 Passed** (`0 Failed`, `0 Skipped`).
   - `Pencil2.Application.Tests`: **2,060 / 2,060 Passed** (`0 Failed`, `0 Skipped`).
   - `Pencil2.Infrastructure.Tests`: **1,143 / 1,143 Passed** (`0 Failed`, `0 Skipped`).
   - `Pencil2.App.Tests`: **1,278 / 1,282 Passed** (`4 Failed`, `0 Skipped`).
     - All modified branding/settings XAML views pass `XamlDesignRulesTests` and `ViewSmokeTests`.

---

## 4. Pre-Existing Unrelated Failures (Not Modified)

Four pre-existing failures in `Pencil2.App.Tests` (verified outside our edits and reproduced standalone where applicable):
1. `XamlDesignRulesTests.AppXamlStaysWithinTheDesignRuleAllowlist`: pre-existing violations in `dotnet/src/Pencil2.App/Dashboard/Views/DashboardView.xaml` (`R3`: 1 `FontSize` literal, `R6`: 7 spacing violations).
2. `MvvmArchitectureTests.NoDirectToolkitCommandConstruction`: pre-existing 8 direct command constructions in `dotnet/src/Pencil2.App/Dashboard/DashboardViewModel.cs`.
3. `ThemeManagerTests.ApplyInsertsThePersistedDarkThemeAndSwapsBackToLight`: `Expected #FFFFFEFB, Actual #FFFFFFFF` in untouched theme dictionaries.
4. `TimetableParentReviewTests.PressedLessonCapturesMouseUntilReleaseForFastDrags`: pre-existing mouse capture assertion under headless test execution.

---

## 5. Remaining Limits / Notes

- Interactive WPF file dialog opening (`OpenFileDialog`) and native printer spooling (`PrintDialog`) are isolated behind `ISchoolIdentityImagePicker` / print services and exercised up through `FlowDocument` construction, `DocumentPaginator` layout, and QuestPDF byte generation (`GeneratePdf()`).
- Historical document school year preservation, single end-of-document seal placement, and `ShowSeal` default-off across all supported print and PDF entry points are verified via automated FlowDocument visual-tree and QuestPDF output tests.
