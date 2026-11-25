# Teacher window and individual documents — execution handoff

Date: 2026-11-15
Status: implemented and validated in the shared checkout. No commit, push, PR, branch change, live-database migration, or unrelated redesign was performed.

## Outcome

1. The teacher data drawer was replaced by a real modeless WPF `TeacherWindow` (`Show()`, taskbar-visible, resizable, RTL, Pencil2 tokens). Windows are keyed by `(teacherId, data school year)`; reopening the same key activates the existing window, a minimized window is restored, and closing disposes the view-model and its subscriptions. The directory keeps its filters/page/selection.
2. The window edits the annual personal-form supplement: nationality, salary scale, institution appointment date, latest academic/professional qualifications, further qualifications, inspection score/year, administrative score, children, spouse ministry employment with conditional PPR, service history, manual weekly support/activity hours, notes, and reference workload (24 preparatory / 21 qualifying).
3. Manual weekly support/activity hours persist in the teacher's data-school-year context. Teaching hours are derived from distinct saved-timetable periods; joint groups/duplicate copies count once. Planned totals, remaining workload, and numeric excess are shown separately from completed work and from compensation eligibility.
4. Two document actions exist: a concise/comprehensive information card and the teacher personal form. Both use the existing branding snapshot, document school year, QuestPDF preview/save-PDF path, and FlowDocument print path.
5. The personal form is data-driven from this teacher's stored profile and saved timetable. The normal synthetic example is exactly two A4 pages with actual classes, subjects, pupil counts, timetable cells, workload, and signatures.
6. Assignment/timetable identity uses the persisted timetable and confirmed assignments. Concrete class/subject differences are listed. **No preferred-source bypass remains**: both document actions stay blocked while any difference remains; the user must correct assignments or the saved timetable, then press `تحديث وإعادة الفحص` to reload and revalidate.
## New paths

Domain/Application:
- `dotnet/src/Pencil2.Domain/Teachers/TeacherProfileDetails.cs`
- `dotnet/src/Pencil2.Application/Teachers/TeacherProfileData.cs`
- `dotnet/src/Pencil2.Application/Teachers/TeacherTeachingData.cs`

Infrastructure:
- `dotnet/src/Pencil2.Infrastructure/Data/TeacherProfileDetailsEntityConfiguration.cs`
- `dotnet/src/Pencil2.Infrastructure/Repositories/EfTeacherProfileDetailsRepository.cs`
- `dotnet/src/Pencil2.Infrastructure/Repositories/EfTeacherRosterQuery.cs`
- `dotnet/src/Pencil2.Infrastructure/Migrations/20261115174147_0024_TeacherProfileDetails.cs`
- `dotnet/src/Pencil2.Infrastructure/Migrations/20261115174147_0024_TeacherProfileDetails.Designer.cs`

App:
- `dotnet/src/Pencil2.App/Teachers/TeacherWindowService.cs`
- `dotnet/src/Pencil2.App/Teachers/TeacherWorkspaceViewModel.cs`
- `dotnet/src/Pencil2.App/Teachers/TeacherWorkspaceViewModel.Rows.cs`
- `dotnet/src/Pencil2.App/Teachers/TeacherWorkspaceViewModel.Documents.cs`
- `dotnet/src/Pencil2.App/Teachers/TeacherWorkspaceViewModel.PendingChanges.cs` (interrupted-attempt partial; now wired into reload/editor/document output)
- `dotnet/src/Pencil2.App/Teachers/Documents/TeacherDocumentSnapshot.cs`
- `dotnet/src/Pencil2.App/Teachers/Documents/TeacherDocumentPdf.cs`
- `dotnet/src/Pencil2.App/Teachers/Documents/TeacherDocumentPrintService.cs`
- `dotnet/src/Pencil2.App/Teachers/Documents/TeacherDocumentLabels.cs`
- `dotnet/src/Pencil2.App/Teachers/Views/TeacherWindow.xaml` / `.xaml.cs`
- `dotnet/src/Pencil2.App/Teachers/Views/TeacherWorkspaceView.xaml` / `.xaml.cs`

Tests:
- `dotnet/tests/Pencil2.App.Tests/Teachers/TeacherDocumentPdfTests.cs`
- `dotnet/tests/Pencil2.App.Tests/Teachers/TeacherWorkspaceOutputGatingTests.cs`
- `dotnet/tests/Pencil2.Application.Tests/Teachers/TeacherWorkloadTests.cs`
- `dotnet/tests/Pencil2.Application.Tests/Teachers/TeacherProfileServiceTests.cs`
- `dotnet/tests/Pencil2.Infrastructure.Tests/Data/TeacherProfilePersistenceTests.cs`
## Modified paths (feature scope)

- `dotnet/src/Pencil2.App/Services/AppComposition.cs` — registers the window service, workspace view-model, profile/teaching services, and document print service.
- `dotnet/src/Pencil2.App/Teachers/TeachersViewModel.cs` — removes the detail-drawer dependency; `OpenRowCommand` opens the independent window with the loaded data year and current cycle.
- `dotnet/src/Pencil2.App/Teachers/Views/TeachersView.xaml` — removes the teacher data drawer; keeps the editor drawer and directory state.
- `dotnet/src/Pencil2.Application/Staff/StaffTimetable.cs` — adds optional room and activity identity to `StaffLesson`.
- `dotnet/src/Pencil2.Infrastructure/Repositories/JsonStaffTimetableReader.cs` — emits room/activity identity from typed timetable activities.
- `dotnet/src/Pencil2.Infrastructure/Data/Pencil2DbContext.Modules.cs` — adds profile/posting DbSets and configurations.
- `dotnet/src/Pencil2.Infrastructure/Data/ServiceCollectionExtensions.cs` — registers profile repository and roster query.
- `dotnet/src/Pencil2.Infrastructure/Migrations/Pencil2DbContextModelSnapshot.cs` and `Migrations/README.md` — regenerated snapshot and catalog entry for `0024`.
- `dotnet/tests/Pencil2.App.Tests/Theming/ViewSmokeTests.cs` — smoke-tests `TeacherWorkspaceView` in both themes.
- `dotnet/tests/Pencil2.App.Tests/CompositionTests.cs` — verifies the teacher window graph resolves from the production composition.
- Feature READMEs: `Pencil2.App/Teachers/README.md`, `Pencil2.App/Teachers/Views/README.md`, `Pencil2.Application/Teachers/README.md`, `Pencil2.Domain/Teachers/README.md`, `Pencil2.Infrastructure/Repositories/README.md`.
## Design choices

- Annual persistence is a new `teacher_profile_details` aggregate plus `teacher_qualifications` and `teacher_service_history` child tables. The core `teachers` row remains the source of identity/professional fields; no field was duplicated. Nullable columns preserve “not recorded” versus `0`/`false`.
- `TeacherProfileDetails` is `IAudited`. The EF repository explicitly marks the aggregate `updated_at` modified for child-only edits, so concurrency and audit rows are written. `ExpectAbsent` prevents a save loaded before another session created the row from overwriting it.
- Workload arithmetic is pure: distinct `(cycle, day, period, slot)` timetable periods + manually entered support/activity hours. Manual totals never become timetable positions. Joint-group copies count once. Labels distinguish planned weekly allocation from completed work and numeric excess from compensation eligibility.
- Roster pupil counts come from `students` grouped by `(school_year, cycle_code, section)`, including non-active enrolment statuses, not from grade records.
- The personal form page 1 covers identity, personal/professional fields, qualifications, family/evaluation, and contact. Page 2 repeats identity/year and covers service history, assigned classes/subjects/weekly load/pupil counts, workload, institutional structure, the saved timetable, and employee/head/inspector signatures.
- The personal form uses `PdfDocumentTheme` portrait A4 pages with white paper/black text, dynamic OTM tables (repeated headers; additional pages for exceptional overflow), and no dummy records. The reference’s fixed institution/year/cycle headings were not copied.
- Document capture clones the teacher and profile lists at snapshot time. Renderers never read the live window or query state. Concise cards retain contact data; cycle/source/scope/gender storage codes are translated.
## Required gating correction

The first implementation allowed a user-selected “use timetable” / “use assignments” source to unlock output. That was removed completely. `CanBuildDocuments` is now `HasTeacher && !HasMismatch`. The window shows the concrete difference rows and the only path is:

1. correct the assignment/affiliation records or edit and save the timetable;
2. press `تحديث وإعادة الفحص` (reload/revalidate);
3. output becomes available only when the differences are gone.

`TeacherWorkspaceOutputGatingTests.MismatchBlocksOutputUntilAssignmentsAreActuallyCorrected` asserts that both preview commands produce nothing while the difference remains, then corrects the assignment, reloads, and verifies both document kinds are produced. `MissingTimetableIdentityMatchIsSurfacedAndBlocksPersonalForm` covers unmatched/ambiguous identity. `QualificationAndServiceEditsPersistThroughWindowSave` covers the editable service/qualification path.
## Commands and outcomes

Build (default output):
`dotnet build dotnet/Pencil2.sln -c Debug -v:minimal`
Result: succeeded, 0 warnings, 0 errors.

Build (separate artifacts, to avoid locking a running GUI):
`dotnet build dotnet/Pencil2.sln -c Debug --artifacts-path .scratch/teacher-personal-form/execution/artifacts -v:minimal`
Result: succeeded, 0 warnings, 0 errors.

Tests (default output; a `dotnet test --artifacts-path` invocation hit a testhost “Access is denied” process-watch error in this environment, so the already-built default output was used):
- `dotnet test dotnet/tests/Pencil2.App.Tests/Pencil2.App.Tests.csproj -c Debug --no-build -v:minimal`
  Result: 1343 passed, 0 failed, 0 skipped.
- `dotnet test dotnet/tests/Pencil2.Application.Tests/Pencil2.Application.Tests.csproj -c Debug --no-build -v:minimal`
  Result: 2083 passed, 0 failed, 0 skipped.
- `dotnet test dotnet/tests/Pencil2.Infrastructure.Tests/Pencil2.Infrastructure.Tests.csproj -c Debug --no-build -v:minimal`
  Result: 1150 passed, 0 failed, 0 skipped.
- `dotnet test dotnet/tests/Pencil2.Domain.Tests/Pencil2.Domain.Tests.csproj -c Debug --no-build -v:minimal`
  Result: 254 passed, 0 failed, 0 skipped.

Focused feature runs:
- `dotnet test ... --filter "FullyQualifiedName~TeacherDocumentPdfTests"` → 7 passed.
- `dotnet test ... --filter "FullyQualifiedName~TeacherWorkspaceOutputGatingTests"` → 6 passed.
- `dotnet test ... --filter "FullyQualifiedName~TeacherProfilePersistenceTests"` → 4 passed.
- `dotnet test ... --filter "FullyQualifiedName~Pencil2.Application.Tests.Teachers"` → all passed.
## Sample PDF and rendering inspection

Generated by `TeacherDocumentPdfTests` from synthetic data:
- `.scratch/teacher-personal-form/execution/sample-personal-form.pdf`
- `.scratch/teacher-personal-form/execution/sample-page-1.png`
- `.scratch/teacher-personal-form/execution/sample-page-2.png`

Synthetic provenance: the sample teacher (`فاطمة الزهراء بنعلي`, PPR `P-1024`), institution, classes, service rows, and scores are test data. The sample also carries a visible note `بيانات تجريبية للتحقق من التخطيط.`; production output has no such note.

Checks:
- pypdf/PyMuPDF: 2 pages, each `595 x 842` pt (A4 portrait).
- `page1_has_count = False` (the meaningless `العدد: 1` header was removed).
- Text-block bounds: 0 blocks outside either page.
- Visual inspection of rendered pages: page 1 ends with contact data and the non-recorded note; page 2 contains service history, four assigned classes with pupil counts, workload totals (24 reference / 18 teaching / 5 support / 2 activities / 25 total / 0 remaining / 1 excess), structure, the 6-day timetable with classes/rooms, and the three signature spaces. No clipping or overlap was observed.
- `PersonalFormDocumentContainsStoredValuesAndNoDummyYear` also asserts the FlowDocument personal form contains the teacher name, PPR, year, `2APIC-1`, `الرياضيات`, school name, and service institution, and does not contain `2026-2026`. Concise card tests assert contact data remains and raw `agent_xml` / `teaching_assignment` / `secondary_collegial` codes are not printed.

PyMuPDF was installed only under `.scratch/teacher-personal-form/execution/pylibs` for local rendering inspection; it is not a project dependency or production artifact.
## Limitations and residual notes

- No interactive GUI automation was run. The independent window is validated by WPF view construction in both themes, production DI resolution, view-model gating tests, and the standard WPF modeless window implementation; native chrome/resize/taskbar behavior is framework-provided.
- The FlowDocument print path is a parallel renderer to QuestPDF. It uses the same captured snapshot, branding, A4 page setup, and data, but it is not pixel-identical to the PDF preview. The two-page layout assertion applies to the normal QuestPDF personal form.
- Exceptional record volume (many service/qualification rows) intentionally adds continuation pages with repeated table headers and page numbers rather than truncating or shrinking text. The normal synthetic dataset is exactly two pages.
- The affiliation/assignment review tab embeds the existing `TeacherDetailView`, preserving its review/correction commands and historical guards; its internal page header remains visible inside that tab.
- No unresolved build, test, PDF-generation, or rendering failure was observed.
## Integration corrections found by repository checks

- The Application architecture scan matches source by `class <TypeName>` text. The service-history child/row types were renamed `TeacherPostingRecord` / `TeacherPostingRow` so they do not prefix-collide with `TeacherService` and hide its `Capability.*` source.
- `TeacherProfileService.IsWritable` is annotated `[ReadOnlyOperation]`; it is a capability probe, not a write boundary.
- The EF migration was regenerated after the rename (`20261115174147_0024_TeacherProfileDetails`).
- XAML spacing/font values in the new window were normalized to the existing Pencil2 tokens; the XAML design-rule ratchet and MVVM fire-and-forget checks remain unchanged and pass.