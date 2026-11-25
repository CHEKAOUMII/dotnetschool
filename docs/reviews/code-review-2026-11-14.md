# Code Review — Working tree vs `HEAD` (2026-11-14)

> **Fixed point:** `HEAD` = `04e5274` (`feat: update student profile UI, health section, dashboard views, and themes`). All work under review is **uncommitted**. No commits are included in this review.
>
> **Diff:** 47 modified tracked files, +3,804 / −565 lines, plus 33 untracked new source files. `git diff HEAD` does not include the untracked files; their contents were read directly.
>
> **Files under review, by area:**
> - Settings / identity: `Settings/SchoolIdentityViewModel.cs` (+602), `Settings/Views/SchoolIdentityView.xaml` (+490), `Settings/WpfSchoolIdentityImageService.cs` (new), `Application/SettingsMin/*` (`SchoolIdentity.cs`, `DocumentBrandingSnapshot.cs`, `ISchoolIdentityStore.cs`, `SchoolIdentityImageInspector.cs`, `SchoolIdentityService.cs`)
> - Document output: `Common/Documents/*` (16 new files), `Students/StudentListPdfDocument.cs`, `Teachers/TeacherListPdfDocument.cs`, `Timetable/Output/TimetablePdfDocument.cs`, `Timetable/Output/TimetablePdfSnapshot.cs`
> - Print services and view models: `Staff/{Compensation,DailyReport,Performance}PrintService.cs` and their view models, `Students/StudentListPrintService.cs`, `Teachers/TeacherListPrintService.cs`, `Timetable/Output/FlowDocumentTimetablePrintService.cs`, `Timetable/Output/TimetablePrintDocumentBuilder.cs`, `Timetable/Output/TimetablePrintRequest.cs`, `StudentProfile/{ProfilePrintPreview,StudentProfilePrintService}.cs`
> - Dashboard: `Dashboard/DashboardViewModel.cs` (+319), `Dashboard/StudentDashboardQuery.cs` (+272), `Dashboard/Views/DashboardView.xaml` (+733), `Dashboard/JourneyModels.cs`
> - Shell, theme, packaging: `Shell/ShellViewModel.cs`, `Shell/ShellWindow.xaml{,.cs}`, `App.xaml.cs`, `Services/AppComposition.cs`, `Pencil2.UI/Themes/Tokens.xaml`, `Pencil2.App.csproj`, `package-win-x64.ps1`, `Directory.Packages.props`
> - Tests: `DashboardTests.cs`, `Settings/SchoolIdentityViewModelTests.cs` (+388), `ShellViewModelTests.cs`, `Students/StudentsListViewModelTests.cs`, `Teachers/TeachersViewModelListTests.cs`, `Common/*`, `Timetable/*`, `Pencil2.Application.Tests/Settings`, `Pencil2.Infrastructure.Tests/Settings`
>
> **Standards sources:** no `CONTRIBUTING.md` or `CODING_STANDARDS.md` exists in this repo. Standards were taken from `README.md` ("Global Invariants", "Global Side Effects"), `GLOSSARY.md`, `docs/adr/0001`–`0002`, `docs/agents/domain.md`, `docs/error-handling-review.md`, the `## Invariants` sections of the affected module READMEs, and the Fowler smell baseline. `dotnet/.editorconfig` and `dotnet/Directory.Build.props` are treated as tooling-enforced and therefore out of scope.
>
> **Spec source:** `.scratch/school-document-branding/spec.md` ("خطة تحديث إعدادات المؤسسة وشعارات الوثائق", 2026-11-13). `.scratch/school-document-branding/implementation-report.md` and `parent-review.md` were treated as claims to verify, not as evidence.

---

## Standards

### Hard violations

1. **`Dashboard/StudentDashboardQuery.cs` — silent bare catch on subject aliases**
   Lines 66–73 wrap the alias lookup in `try { … } catch { aliases = null; }`. This breaches `docs/error-handling-review.md` E1 (one error policy decides log and user text for every failure) and its Task 8 rule "Narrowed Bare/Empty Catches". The failure is silent, unlogged, and unclassifiable; the dashboard then renders without subject ratios with no trace of why.
   **Verified:** present at `StudentDashboardQuery.cs:70-72`.

2. **`Pencil2.App.csproj` — `InternalsVisibleTo` for an assembly that does not exist**
   `<InternalsVisibleTo Include="DocumentOutputIntegrationProof" />` (line 36) names an assembly that exists nowhere in the repo. Either a proof project was removed without cleaning the grant, or a planned project was never added. Both leave an unnecessary internals grant in the shipping assembly.
   **Verified:** present at `Pencil2.App.csproj:36`; no matching project in `dotnet/`.

3. **`tests/Architecture/MvvmArchitectureTests.cs` — architecture invariant relaxed to admit new code**
   The allowlist gains `PdfPreviewView.xaml.cs::Save_Click` and `PdfPreviewView.xaml.cs::Retry_Click`, i.e. two new `async void` fire-and-forget handlers are admitted by weakening the test rather than by avoiding the pattern. This is a hard violation because the test exists to enforce the invariant the diff is now carving holes in.
   **Verified:** present at `MvvmArchitectureTests.cs:103-104`.

4. **User-facing Arabic literals added in code instead of the resource files**
   `docs/error-handling-review.md` E9 requires user-visible text to come from `Strings.resx` / `Strings.fr.resx` so the two locales stay in parity. New hard-coded literals appear in `SchoolIdentityViewModel` (`CorruptStoredImageMessage`, "تعذر قراءة الصورة المحددة."), `DocumentOutputLimitException`, `SchoolIdentityService`, `SchoolIdentityImageInspector`, `WpfSchoolIdentityImageService`, `PdfPreviewView.xaml.cs`, and `FlowDocumentBrandingBuilder`. The same files already call `_localizer.GetString` elsewhere, so the mixed convention is newly introduced by this change.

5. **`SchoolIdentityViewModel` self-composes its own service**
   `_identityService = identityService ?? new SchoolIdentityService(_store, _actor, _imageNormalizer);` constructs the application service inside the view model even though `AppComposition` registers it. `Settings/README.md` and `Services/README.md` document `AppComposition` as the single composition root; this bypasses it and makes the service substitution in tests diverge from production wiring.

### Judgement calls (smell baseline)

6. **Likely *Duplicated Code* + *Speculative Generality* — branding capture ignores the existing service method**
   `ISchoolIdentityService.CaptureBrandingAsync` already exists (`SchoolIdentityService.cs:72`) but is used only by tests. Ten call sites instead repeat `GetAsync(...)` + `DocumentBrandingSnapshot.FromIdentity(...)`: all six staff/students/teachers/timetable print services, `TimetableViewModel`, `TimetableRedistributionViewModel` (two identical private `CaptureBrandingAsync` copies), and `Compensation`/`DailyReport`/`PerformanceViewModel`. Either the service method should be the single entry point or it should not exist.

7. **Likely *Data Clumps* — `Branding` and `ShowSeal` always travel together**
   The pair is added to six request records and to `PdfDocumentMetadata`, while `ShowSeal` already lives inside `DocumentBrandingSnapshot`, and `showSeal || effectiveBranding.ShowSeal` is re-derived at seven sites. One `DocumentBrandingRequest` type would carry both and centralise the precedence rule.

8. **Likely *Duplicated Code* — shared shapes repeated across the new document layer**
   `PdfInputSize` character arithmetic is hand-rolled in `StudentListPdfDocument`, `TeacherListPdfDocument`, and `TimetablePdfSnapshot.Capture`; `WithSeal` is copied across three documents; the "walk parents, reject `ReparsePoint`" guard appears four times (`BrowserProfileLease.EnsureNoReparse` / `EnsureTreeHasNoReparse`, `PendingStageCleanup`, `StagingCleanupJournal.ValidateRoot`). Separately, `FlowDocumentBrandingBuilder.AddLetterhead` / `AddApprovalFooter` is mirrored layout-for-layout by `PdfDocumentTheme.ComposeLetterhead` / `ComposeApprovalFooter`, which is the same layout implemented twice in two rendering stacks.

9. **Likely *Repeated Switches* + *Duplicated Code* — triplicated image slots in `SchoolIdentityViewModel`**
   Ministry logo, seal, and institution logo each get an identical `Base64` / `Preview` / `Scale` / `Error` / `Has*` block, nine paired commands, and the same `switch (slot)` repeated in `ApplyPickedImageBytes`, `RemoveAsset`, and `SetSlotError`. A single slot→binding map would collapse all three.

10. **Likely *Duplicated Code* + *Primitive Obsession* — `PreviewPdfAsync` copied three times**
    `StudentsListViewModel.PreviewPdfAsync`, `TeachersViewModel.PreviewPdfAsync`, and `Timetable(Redistribution)ViewModel.PreviewPdfAsync` share the same 40-line shape: `CheckInputSize(new(count, 0))` → branding → metadata → `TryOpenPreviewAsync(new(document.Metadata, document, document.InputSize))` → `PreviewAdmission.Closing` toast. The literal `0` and the redundant `Metadata` re-submission are primitive stand-ins for a proper document-request type.

11. **Likely *Primitive Obsession* + *Mysterious Name* — dashboard mode strings and unnamed thresholds**
    `string _subjectViewMode = "students"` with `string.Equals(..., "teachers", ...)` repeated across three methods. Policy constants `> 36`, `>= 32`, `> 220`, `>= 150`, `<= 12` are unnamed, and `maxNormalAge = isQualifiant ? 19 : 16` contradicts its own display label ("السلك التأهيلي (15 - 18 سنة)").

12. **Likely *Speculative Generality* — test-only hooks in the save path**
    `PdfSaveWriter.CommitBoundaryProbe` and `CleanupInactive(root = null)` exist only for tests, and `SaveStatus.Conflict` duplicates `SaveFailure.DestinationConflict` with no distinct behaviour behind it.

13. **Inconsistent token usage — hard-coded brushes in one print service**
    `TimetablePrintDocumentBuilder.cs` hardcodes `Brushes.Black` while the sibling print services in this same change adopt `ThemeBrushes.Get("Pencil.Print.Text", …)`.

---

## Spec

### (a) Missing or partial requirements

1. **Seal option is absent from most document previews**
   Spec: «رأس المؤسسة وشعار الوزارة، وخيار الطابع في المعاينة» — [institution header and ministry logo, *and the seal option in the preview*] (خطة العمل §4, batch 1/batch 2 table).
   Implemented only for PDF previews (`PdfPreviewView.xaml` `ShowSealCheckBox`), the timetable FlowDocument preview (`FlowDocumentTimetablePrintService`), and `ProfilePrintPreview`. `DailyReportPrintService`, `CompensationPrintService`, `PerformancePrintService`, `StudentListPrintService`, and `TeacherListPrintService` contain no in-preview checkbox — the seal can only be changed from the page view model before printing. **Partial.**

2. **Snapshot capture bypasses the new application service**
   Spec: «تُضاف خيارات المظهر إلى طلبات الإخراج الحالية، وتُمرر إلى مولد الوثيقة، بدلاً من تكرار قراءة الإعدادات في كل صفحة أو أثناء رسم الصفحات» — [display options are added to existing output requests and passed to the document generator, instead of repeating the settings read per page or during page drawing] (§4).
   `SchoolIdentityService.CaptureBrandingAsync` exists, but only the Settings page uses the service. `DailyReportViewModel`, `CompensationViewModel`, `StudentsListViewModel`, `TeachersViewModel`, `TimetableViewModel`, and `TimetableRedistributionViewModel` each call `DocumentBrandingSnapshot.FromIdentity(await store.GetAsync())` themselves, and five print services (`StudentListPrintService:49`, `TeacherListPrintService:55`, `PerformancePrintService:47`, `CompensationPrintService:57`, `FlowDocumentTimetablePrintService`) keep a fallback `identityStore.GetAsync` read at print time. **Partial.**

### (b) Behaviour not requested by the spec (scope creep)

3. **Dashboard journey/timeline work** — `DashboardViewModel.cs` +319, `StudentDashboardQuery.cs` +272, `DashboardView.xaml` +733, `JourneyModels.cs`, `DashboardTests.cs` +94. Nothing in the spec mentions the dashboard.

4. **Shell, theme, and packaging changes** — `ShellViewModel` / `ShellWindow.xaml.cs` preview-close lifecycle, `Pencil2.UI/Themes/Tokens.xaml` (`Pencil.RadiusPill` 999→6, an app-wide visual change), `App.xaml.cs` DI, and the new `package-win-x64.ps1` plus WebView2 dependency. Unrequested. The `RadiusPill` change carries an explanatory comment (WPF `Border` clamps X/Y radii independently), but it still alters every pill-shaped surface in the application.

5. **New PDF document types and commands**
   Spec: «لا تشمل المهمة إنشاء أنواع وثائق غير موجودة أو إضافة إخراج PDF لكل تقرير لا يدعمه حالياً» — [the task does not include creating document types that do not exist, or adding PDF output to each report that does not currently support it] (§4).
   The diff adds `StudentListPdfDocument`, `TeacherListPdfDocument`, `TimetablePdfDocument`, and a `PdfPreviewCommand` where `HEAD` had no PDF path at all (`git show HEAD:StudentsListViewModel.cs` contains no PDF code).

6. **Lossy auto-downscaling of accepted images** — `WpfSchoolIdentityImageNormalizer` (lines 99–104) repeatedly resamples the PNG until it is ≤2 MiB. The spec only sets «حد مقترح للملف المختار: 2 ميبيبايت» — [a proposed limit for the *selected file*: 2 MiB] (§1 decision 4); silently reducing output quality was not asked for.

7. **Signature rendering retained** — the director signature is still rendered in the letterhead/footer even though the spec defers it: «إضافة توقيع المدير كصورة اختيارية بعد إكمال مسار الشعار والطابع» — [adding the director's signature as an optional image after completing the logo-and-seal path] (§ "اقتراحات لاحقة مستقلة").

### (c) Implemented but wrong

8. **Live settings read at output time**
   The print-service fallbacks in finding 2 re-read `school_identity` whenever the request carries no branding, contradicting «تُلتقط عند إنشاء المعاينة، ولا يحتفظ القالب بمسار صورة أو قراءة حية من صفحة الإعدادات» — [captured when the preview is created; the template retains no image path or live read from the settings page] (§3).
   **Consequence:** a print launched from an open preview can render branding that differs from the preview the user was looking at, which directly contradicts §4's «المعاينة المفتوحة تظل ثابتة إن تغيرت الإعدادات لاحقاً» — [an open preview stays fixed if settings change later].

9. **Legacy stored assets silently dropped from every document**
   `SchoolIdentityImageInspector.TryDecodeBase64` applies the *new* 2 MiB / 4096 px limits to already-stored values, so `DocumentBrandingSnapshot.FromIdentity` maps any over-limit (but otherwise valid) stored logo or seal to `ImmutableArray.Empty`, and every document prints without it. Only the Settings page surfaces the error.
   Spec: «لا يلزم المستخدم بإعادة الرفع إذا كانت البيانات القديمة صالحة» — [the user must not be forced to re-upload if the legacy data is valid] (§5), and «الصورة غير الصالحة تُعرض كخطأ قابل للإصلاح دون تعطيل الصفحة أو محو بقية الهوية» — [an invalid image is shown as a repairable error without disabling the page or wiping the rest of the identity].
   **Verified:** `DocumentBrandingSnapshot.cs:106-109` (`DecodeImmutable` → `ImmutableArray.Empty`) and `SchoolIdentityImageInspector.cs:77-79` (size check rejects on the way in).
   **Fix direction:** distinguish validation-of-new-input from decode-of-stored-value, so legacy bytes are rendered as-is and only flagged in the UI.

10. **Identity year used as the document year in the settings preview**
    `SchoolIdentityViewModel.RefreshPreview` sets `yearForPreview = SchoolYear`, the identity field, against «لا يُستخدم حقل سنة الهوية لتغيير سنة الوثائق التاريخية» — [the identity year field is not used to change the year of historical documents] (§ decision 7). Cosmetic for a trial preview, but it is the identity field feeding a rendered document year, which is exactly the coupling the spec forbids.

---

## Summary

- **Standards: 13 findings** — 5 hard violations (hard-coded Arabic literals, self-composing view model, ghost `InternalsVisibleTo`, allowlisted `async void` handlers, bare catch) and 8 judgement calls. **Worst in this axis:** `MvvmArchitectureTests` being weakened to admit two new `async void` handlers — that erodes the guarantee the test exists to enforce, and it will now silently admit the same pattern next time.
- **Spec: 10 findings** — 2 missing or partial, 5 scope creep, 3 implemented wrong. **Worst in this axis:** legacy stored images being silently discarded from every document by `DocumentBrandingSnapshot.FromIdentity`.

No single winner is picked across the two axes, by design: a change can implement exactly the wrong thing while following every convention, or the right thing while breaking convention, and ranking one against the other is what this separation exists to prevent.

---

## Carry-over from `code-review-2026-11-12.md` (verified, still open)

The 2026-11-12 review of the Dashboard working tree raised two hard violations that this diff touches but does not resolve:

- `DashboardViewModel.cs` still constructs eight `RelayCommand` / `RelayCommand<T>` instances directly (lines 141–148), against `docs/dotnet-migration/decisions.md` (`D-EH6`) and `MvvmArchitectureTests.NoDirectToolkitCommandConstruction`.
- `DashboardView.xaml` still has no entry in the XAML design-rule allowlist under `dotnet/tests/Pencil2.App.Tests/Architecture/`.

Both are within the standards axis above but were not raised by this review's standards pass, which is why they are listed separately.

## Scope note

`.scratch/school-document-branding/spec.md` covers only the identity/branding work, yet roughly a third of this diff is Dashboard, Shell, theme, and packaging change that the spec never mentions. Those changes cannot be judged on the Spec axis until they have their own specification; until then the Spec axis will keep reporting them as creep. They are, however, fully in scope for the Standards axis.

No build or test run was performed as part of this review. Findings are based on reading the diff and the new files; the three findings marked **Verified** were checked directly against source.
