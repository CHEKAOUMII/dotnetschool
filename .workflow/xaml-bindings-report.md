# XAML Bindings Report (W8)

Date: 2026-10-08. Scope: `GradesSheetsView` verification vs the original
`grades-sheets` screen, plus a read-only scan of every other view against
its view-model. All 26 XAML files under `dotnet/src/Pencil2.App` (plus
`Themes.xaml`/`App.xaml`, which carry no view bindings) were inspected
against the referenced VM/DTO sources listed per view.

## 1. GradesSheetsView verdict: bindings clean, screen-purpose mismatch open

Files: `dotnet/src/Pencil2.App/Grades/Views/GradesSheetsView.xaml`,
`GradesSheetsView.xaml.cs`. **No edits were required: every binding
resolves** (details in §2). `x:Class` matches the code-behind namespace,
class name, and `InitializeComponent` call.

### The "overwrite" did NOT land — screen-purpose mismatch (needs owner decision)

- Original (`D:/Projects/gestionScholaire3/grades-sheets.html` +
  `js/pages/grades-sheets.js`): **grading-sheet generation** ("أوراق
  التنقيط") — Level/Class/Subject/Semester selects → "توليد" builds a
  printable sheet (letterhead, Massar code + full name rows, الفرض 1–4
  columns, signature boxes) → "معاينة" via PrintSystem (Print + PDF).
- Current .NET view: **grade-entry grid** ("إدخال النقط") with
  تحميل/حفظ bound to `GradesSheetsViewModel` (server paging, `GradeFilter`,
  `IGradeStore.SaveAsync`).
- Rewriting the XAML to the sheet-generation screen is impossible within
  W8 scope: it needs a new VM shape (level/class/subject options,
  generated sheet rows, print/export commands) and `GradesViewModels.cs`
  is owned by the rules-grades-core worker. Rebinding the current XAML to
  a hypothetical new VM would *create* binding errors, the opposite of
  this task. **Recommendation:** keep the current file (bindings valid)
  and schedule a follow-up work item "rebuild grades-sheets as sheet
  generation (VM + view + print)" owned by rules-grades-core.

### DataContext: correct by design, no file fix needed

- `grades-sheets` is registered in `PageRegistrations.All` (line 30) as
  `GradesSheetsViewModel` → `GradesSheetsView`, matching every other page.
- No view in the app sets its own `DataContext` (repo-wide search: only
  `App.xaml.cs` sets the shell's); views receive it as content hosted in
  `ShellViewModel.CurrentContent`. Constructing the VM in code-behind
  would break this pattern (the VM requires `IGradeStore`).
- App-wide gap (not a file error): `RegisterFactories()` is never called
  by the composition root and `TryGetViewType()` has no consumer (no
  `DataTemplate`s map VMs to views), so navigation to any module page
  currently resolves nothing. Owned by shell-foundation.

## 2. GradesSheetsView binding checklist (all resolve)

| XAML line | Binding | Source |
|---|---|---|
| 16–24 | `Filter.SchoolYear/CycleCode/ClassName/Subject/Semester` | `GradeFilter` (`Application/Grades/GradeStore.cs`) — all five exist |
| 26/27/28/31/43/44/45 | `Page`, `LoadCommand`, `SaveCommand`, `Rows`, `IsBusy`, `Total`, `StatusMessage` | `GradesSheetsViewModel` — all exist |
| 34–38 | `StudentCode`, `StudentName`, `Subject`, `Semester`, `Grade` | `GradeRowViewModel` — all exist |

Observation (VM behavior, not a binding error): `LoadAsync` never sets
`GradeRowViewModel.StudentName`, so the "الاسم" column renders empty until
the store/VM populates it. Owned by rules-grades-core.

## 3. Other-views scan: mismatches

Only `ShellWindow.xaml` has binding misses (3, all masked at runtime by
`FallbackValue`, so they render but never update). Every other view is
clean — see §4.

| View | Line | Binding used | Expected property |
|---|---|---|---|
| `Shell/ShellWindow.xaml` | 4 | `SchoolTitle` (Title) | New `string SchoolTitle` on `ShellViewModel`, or drop the binding and keep the literal title |
| `Shell/ShellWindow.xaml` | 27 | `SwitcherLabel` | New `string SwitcherLabel` on `ShellViewModel`, or drop the binding |
| `Shell/ShellWindow.xaml` | 33 | `ThemeGlyph` | New `string ThemeGlyph` on `ShellViewModel` (update on theme toggle), or drop the binding |

Related observation (not a binding error): `SchoolNameText` /
`SchoolTypeText` (lines 21–24) are `x:Name`d but never assigned in
`ShellWindow.xaml.cs`, so the top-bar identity block is always blank.

## 4. Other-views scan: clean (view → VM/row sources checked)

| View | View-model + row types verified |
|---|---|
| `Absences/Views/AbsencesView.xaml` | `AbsencesViewModel`; `AbsenceDto` (9 columns) |
| `Absences/Views/AbsenceWeeklyView.xaml` | `AbsenceWeeklyViewModel`; `WeeklySheetRow`, `DayMarks[0..5]` indexer |
| `Absences/Views/AbsenceAnalyticsView.xaml` | `AbsenceAnalyticsViewModel`; `AbsenceStatsDto.TotalHours/TopAbsentees`, `AnalyticsBand`, `TopAbsenteeDto` |
| `Correspondence/Views/CorrespondenceView.xaml` | `CorrespondenceViewModel`; `CorrespondenceLetterDto` (7 columns) |
| `Dashboard/Views/DashboardView.xaml` | `DashboardViewModel`; `KpiTile`, `ChartSeries`, `IsBusy` trigger |
| `Exams/Views/ExamsScheduleView.xaml` | `ExamsScheduleViewModel`; `ExamSession` (7 columns) |
| `Exams/Views/ExamsRoomsView.xaml` | `ExamsRoomsViewModel`; `SelectedSession.*`, `ProctorInvitation` |
| `Exams/Views/ProctorsView.xaml` | `ProctorsViewModel`; `ProctorAssignment`, `ProctorLoad`, `ProctorNeed` |
| `Grades/Views/GradesResultsView.xaml` | `GradesResultsViewModel`; `StudentResultRow` (8 columns) |
| `ImportCenter/Views/ImportCenterView.xaml` | `ImportCenterViewModel`; `ImportReviewReport`, `RowReject` |
| `Reports/Views/ReportsView.xaml` | `ReportsViewModel`; `ReportDefinition` (incl. `DisplayMemberPath`) |
| `Settings/Views/SetupView.xaml` | `SetupViewModel` (flow state + 4 commands) |
| `Settings/Views/SchoolIdentityView.xaml` | `SchoolIdentityViewModel` (12 fields + Load/Save) |
| `Settings/Views/UsersAdminView.xaml` | `UsersAdminViewModel`; `UserAdminDto`, `x:Static AvailableRoles` |
| `Staff/Views/StaffView.xaml` | `StaffViewModel`; `StaffAttendanceDay`, `Notification` |
| `StageRules/Views/StageRulesView.xaml` | `StageRulesViewModel`; `RuleRowViewModel` (7 columns) |
| `StudentProfile/Views/StudentProfileView.xaml` | `StudentProfileViewModel`; `Risk.Final.Label/Score`, `Risk.Recommendation`, `BmScores` KVP (`Value.Score/Level`) |
| `Students/Views/StudentsListView.xaml` | `StudentsListViewModel`; `StudentDto` (8 columns) + paging |
| `Students/Views/StudentEditorView.xaml` | `StudentEditorViewModel` (12 fields + Save/New) |
| `Students/Views/StudentFilesView.xaml` | `StudentFilesViewModel`; `StudentFileRow` (`Student.*`, `DocsCount`) |
| `Students/Views/StudentMovementsView.xaml` | `StudentMovementsViewModel`; `MovementStats`, `StudentMovementRow` |
| `Students/Views/StudentsStatusView.xaml` | `StudentsStatusViewModel`; `StatusSummary`, `StudentWithStatus` |
| `Teachers/Views/TeachersView.xaml` | `TeachersViewModel`; `TeacherListItem` (5 columns) |
| `Timetable/Views/TimetableView.xaml` | `TimetableViewModel`; `MergedBlock` (7 columns) |

Notes: nullable-path bindings (`Stats.*`, `Review.*`, `SelectedSession.*`,
`Risk.*`, `Summary.*`) fail silent/empty by design, not errors;
`DayMarks[i]` indexer bindings are valid on `IReadOnlyList<string>`;
`x:Static vm:UsersAdminViewModel.AvailableRoles` resolves (static property
exists, xmlns maps to `Pencil2.App.Settings`).
