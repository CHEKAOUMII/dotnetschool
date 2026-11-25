# Pencil2 codebase quality critique

Date: 2026-11-14  
Scope: current working tree of the five .NET/WPF production projects and selected tests, including uncommitted document-output work.

Follow-up: [claim verification and implementation](codebase-quality-implementation-2026-11-14.md). The findings and validation below describe the original reviewed snapshot.

## Summary

**Verdict: a solid architectural foundation with uneven adoption—not a codebase that needs a rewrite.** Shared components are meaningful and widely used. The bigger problem is that some screens bypass them, while some business rules remain independently assembled in multiple places.

This was a read-only source review. No production or test source was changed. Findings describe the reviewed working-tree snapshot, not necessarily the committed branch. No running-interface walkthrough was performed, so this report does not assign a visual UX score or infer whether the interface looks AI-generated.

| Area | Assessment |
| --- | --- |
| Project boundaries | Good separation of Domain, Application, Infrastructure, UI, and App |
| Shared UI components | Substantial actual reuse |
| MVVM centralization | Good foundation, with a confirmed Dashboard exception |
| Business-rule centralization | Incomplete; different paths can produce different results |
| Redundancy | Concentrated in output preparation and repeated interaction wiring |
| Quality enforcement | Useful architecture tests, but some shared contracts remain unchecked |

Priority labels: **P1** means address before release; **P2** means address in the next focused correctness or maintenance pass. Severity is not a claim that a runtime reproduction was executed.

## Critical findings

### 1. [P1] The timetable editor references nonexistent shared resources

Evidence: [TimetableTeacherEditDialog.xaml](../../dotnet/src/Pencil2.App/Timetable/Views/TimetableTeacherEditDialog.xaml), lines 99–100 and 126–127.

Current source excerpts:

```xaml
IsEnabled="{Binding IsNewRoom, Converter={StaticResource Ui.NotBoolConverter}}"
```

```xaml
<Button Content="إلغاء" Style="{StaticResource Ui.Button.Default}"
        Command="{Binding CancelCommand}" IsCancel="True" Margin="0,0,8,0" />
```

Neither resource key is defined in the inspected source. Existing equivalents are:

- `Ui.InverseBoolean` in [Converters.xaml](../../dotnet/src/Pencil2.UI/Themes/Converters.xaml), line 9.
- `Ui.Button.Secondary` in [Controls.Buttons.xaml](../../dotnet/src/Pencil2.UI/Themes/Controls.Buttons.xaml), line 65.

**Impact:** These are static resource references, so the dialog can fail during XAML loading. A successful build does not establish that every dialog can be instantiated.

**Recommendation:** Use the existing canonical keys. Add resource-reference validation or dialog-instantiation smoke tests. The current design-rule tests check hardcoded values, but do not catch invented resource names.

**Verification boundary:** The source mismatch was verified. The dialog was not opened to reproduce the runtime failure.

## Important findings

### 2. [P2] Shared grading helpers do not guarantee a shared grading policy

Evidence:

- [StudentCardQuery.cs](../../dotnet/src/Pencil2.Application/Students/StudentCardQuery.cs), lines 130–154.
- [StudentAverages.cs](../../dotnet/src/Pencil2.Application/Grades/StudentAverages.cs), lines 73–101.
- [StudentProfileQuery.cs](../../dotnet/src/Pencil2.Application/Profile/StudentProfileQuery.cs), lines 105–126.

The student card pools grades by subject across semesters, then weights the resulting subject averages:

```csharp
SubjectAverageResult average = SubjectAveraging.ComputeOfficialSubjectAverage(
    name, group.Select(g => ((string?)g.Subject, (object?)g.Grade)), context);
```

The profile calls `ComputeStudentAverages`, which computes semester results first:

```csharp
double? general = (result1.Value, result2.Value) switch
{
    ({ } t1, { } t2) => GradeValues.Round2((t1 + t2) / 2),
    ({ } t1, null) => GradeValues.Round2(t1),
    (null, { } t2) => GradeValues.Round2(t2),
    _ => null,
};
```

For the existing card-test data—Mathematics 10 in semester one, Mathematics 14 and Arabic 16 in semester two, coefficients 3 and 2—the formulas yield:

| Path | Calculation | General average |
| --- | --- | ---: |
| Card: weighted annual subject averages | `(12 × 3 + 16 × 2) / 5` | **13.6** |
| Profile: mean of semester averages | `(10 + 14.8) / 2` | **12.4** |

These are mathematically derived from the inspected paths, not an executed cross-screen reproduction.

**Impact:** Arithmetic primitives are shared, but the meaning of the result is not. Users can receive different summaries of the same records when subject coverage differs between semesters.

**Recommendation:** Establish one explicitly named annual-calculation policy and have both queries consume it. If the results are intentionally different, name and label those concepts distinctly instead of treating both as the same general average.

**Behavior decision required:** Existing tests protect the formulas independently. Choosing one formula is a behavior change, not merely a cleanup.

Related coverage:

- [StudentCardQueryTests.cs](../../dotnet/tests/Pencil2.Application.Tests/Students/StudentCardQueryTests.cs), lines 225–240, expects `13.6` for the example above.
- [ProfileAnnualAveragesTests.cs](../../dotnet/tests/Pencil2.Application.Tests/Profile/ProfileAnnualAveragesTests.cs), lines 10–38, protects semester-first averaging with a separate fixture.

### 3. [P2] A duplicated school-year boundary has already drifted

The domain calendar defines the boundary as August:

[SchoolYearCalendar.cs](../../dotnet/src/Pencil2.Domain/Calendar/SchoolYearCalendar.cs), lines 101–104:

```csharp
int startYear = date.Month >= 8 ? date.Year : date.Year - 1;
```

Profile absence grouping reconstructs calendar months using September:

[StudentProfileQuery.cs](../../dotnet/src/Pencil2.Application/Profile/StudentProfileQuery.cs), lines 190–193:

```csharp
return $"{(month >= 9 ? year : year + 1):D4}-{month:D2}";
```

**Impact:** A monthly August absence belonging to data school year `2026/2027` is grouped as **`2027-08`**, rather than **`2026-08`**, when its month lacks an explicit calendar year. The hours remain in the total, but the month label and ordering are wrong.

This is a real persistence shape: [EfAbsenceRepository.cs](../../dotnet/src/Pencil2.Infrastructure/Repositories/EfAbsenceRepository.cs), lines 509 and 558–568, stores canonical months with `AbsenceDate = null` for monthly records.

**Recommendation:** Put school-year-plus-month conversion beside the domain calendar authority and reuse it. Add an August regression test. Existing profile coverage checks September and January, which do not distinguish the competing boundaries.

This is harmful redundancy: one domain rule, two representations, different answers.

### 4. [P2] Dashboard commands bypass the centralized command policy

The shared boundary in [PageViewModel.cs](../../dotnet/src/Pencil2.App/Common/Mvvm/PageViewModel.cs) provides guarded execution and centralized error reporting.

However, [DashboardViewModel.cs](../../dotnet/src/Pencil2.App/Dashboard/DashboardViewModel.cs), lines 141–148, directly constructs eight toolkit commands. Examples:

```csharp
SetAgeGenderFilterCommand = new RelayCommand<string?>(SetAgeGenderFilter);
ToggleAgePercentagesCommand = new RelayCommand(ToggleAgePercentages);
SelectAgeBarCommand = new RelayCommand<BarPair?>(SelectAgeBar);
```

**Impact:** This creates a second command-execution pattern and bypasses the shared error boundary. It does not prove those callbacks currently throw, but it undermines the policy already centralized by the application.

**Executed validation:** `MvvmArchitectureTests.NoDirectToolkitCommandConstruction` fails on these eight occurrences.

**Recommendation:** Use the existing `GuardedSyncCommand` factories. Do not add another command abstraction or simply expand the allowlist.

### 5. [P2] Holiday lookup errors become valid-looking business answers

[DatabaseHolidayProvider.cs](../../dotnet/src/Pencil2.Infrastructure/Data/DatabaseHolidayProvider.cs), lines 28–30:

```csharp
catch (SqliteException ex) when (ex.SqliteErrorCode == 1)
{
    return false;
}
```

The collection lookup similarly returns an empty holiday set on the same error code.

SQLite error code `1` is a general SQL error, not a precise “no holidays configured” signal. Meanwhile, [AbsenceService.cs](../../dotnet/src/Pencil2.Application/Absences/AbsenceService.cs), lines 253–295, trusts `false` to mean the date is not a holiday and validates the date before entering the absence-write transaction.

**Impact:** A schema/query failure can disable holiday validation while leaving the absence write path able to proceed if its other dependencies remain healthy. Other SQLite error codes are not swallowed by these handlers.

**Recommendation:** Propagate the lookup failure, or model “validation unavailable” explicitly. If old-schema compatibility is necessary, detect that condition narrowly rather than converting SQL failure into “not a holiday.” Add coverage proving that unavailable holiday validation prevents an absence write.

This is a correctness fix, separate from behavior-preserving refactoring.

### 6. [P2] Document output is partially centralized, but preparation remains duplicated

The new shared pieces are a good direction:

- [DocumentOutputService.cs](../../dotnet/src/Pencil2.App/Common/Documents/DocumentOutputService.cs)
- [PdfDocumentTheme.cs](../../dotnet/src/Pencil2.App/Common/Documents/PdfDocumentTheme.cs)
- [FlowDocumentBrandingBuilder.cs](../../dotnet/src/Pencil2.App/Common/Documents/FlowDocumentBrandingBuilder.cs)

Students and teachers retain separate print and PDF preparation paths:

| Feature | Print preparation | PDF preparation |
| --- | --- | --- |
| Students | [StudentsListViewModel.cs](../../dotnet/src/Pencil2.App/Students/StudentsListViewModel.cs), line 532 | Same file, line 566 |
| Teachers | [TeachersViewModel.cs](../../dotnet/src/Pencil2.App/Teachers/TeachersViewModel.cs), line 677 | Same file, line 722 |

Each path independently assembles some combination of document school year, branding, seal state, rows, and context. [StudentListPrintService.cs](../../dotnet/src/Pencil2.App/Students/StudentListPrintService.cs) and [TeacherListPrintService.cs](../../dotnet/src/Pencil2.App/Teachers/TeacherListPrintService.cs) also repeat printer-dialog and document-sizing mechanics.

**Impact:** A change to document selection or metadata can require several coordinated edits. The outputs can gradually disagree about what they represent.

**Recommendation:** Share a per-feature document snapshot containing the selected rows and document metadata, then pass it to separate renderers. Extract genuinely identical printer mechanics where useful.

Do not force FlowDocument and QuestPDF into one generic renderer. Different rendering implementations are legitimate; duplicated selection and metadata policy is the more valuable target.

This area is actively changing in the reviewed working tree. Treat it as unfinished consolidation, not dead code to delete immediately.

### 7. [P2] The shared form component has an incomplete validation contract

The TextBox style suppresses WPF’s default validation adorner:

[Controls.Inputs.xaml](../../dotnet/src/Pencil2.UI/Themes/Controls.Inputs.xaml), line 28:

```xaml
<Setter Property="Validation.ErrorTemplate"
        Value="{StaticResource Ui.EmptyErrorTemplate}" />
```

The intended replacement, [FormField.cs](../../dotnet/src/Pencil2.UI/Controls/FormField.cs), only sets its `HasError` state when its explicit `Error` property is populated.

However, [StageRulesView.xaml](../../dotnet/src/Pencil2.App/StageRules/Views/StageRulesView.xaml), lines 488–506, uses `ValidatesOnExceptions=True` without binding `FormField.Error`.

**Impact:** Invalid input can receive a red border without its validation message reaching the inline error area.

**Recommendation:** Bridge child-input validation into `FormField` centrally, or preserve an accessible default error presentation until that bridge exists. This is a shared-component contract problem, not something every form should solve independently.

## Nits and lower-priority redundancy

### Sortable headers repeat behavior, not just appearance

In [StudentsListView.xaml](../../dotnet/src/Pencil2.App/Students/Views/StudentsListView.xaml), six headers repeat command wiring and sort-indicator bindings. The sort key appears separately in `CommandParameter` and `ConverterParameter`; lines 203–220 show the `massar_code` example.

A small feature-local header component could make that key authoritative once. Keep column-specific labels, widths, and content in the feature rather than introducing a universal table framework.

### Large files warrant targeted decomposition, not arbitrary splitting

A file inventory excluding migrations and build output found **22 C#/XAML files exceeding 1,000 lines**. That is a navigation cost, not proof that each file is defective. Extract coherent responsibilities rather than moving methods into partial files and calling the complexity solved.

### Dashboard styling breaks the design-system ratchet

The architecture test reports one unapproved font-size literal and seven off-scale spacing values in [DashboardView.xaml](../../dotnet/src/Pencil2.App/Dashboard/Views/DashboardView.xaml).

## What is working

### Shared UI components have actual adoption

Across the 44 feature-view XAML files matching `src/Pencil2.App/**/Views/*.xaml`:

| Component | Views using it |
| --- | ---: |
| `PageScaffold` | 33 |
| `StateView` | 31 |
| `FormField` | 36 |

These counts measure views containing each component, not the total number of component instances. They demonstrate meaningful adoption rather than an unused shared-components folder.

### MVVM centralization solves real cross-cutting concerns

`PageViewModel` centralizes guarded commands, busy state, error reporting, dirty state, and page cancellation. Preserve that foundation and close the exceptions.

### Architecture rules are executable

[MvvmArchitectureTests.cs](../../dotnet/tests/Pencil2.App.Tests/Architecture/MvvmArchitectureTests.cs) checks command construction, unobserved async calls, raw exception messages, and clock access. [XamlDesignRulesTests.cs](../../dotnet/tests/Pencil2.App.Tests/Architecture/XamlDesignRulesTests.cs) checks design-system usage. These tests caught current drift during this review.

### Not all similarity should be eliminated

Feature-specific layouts, separate rendering backends, and normalization functions with different contracts should remain distinct. A universal table, validator, or output framework would likely make the code harder to maintain.

## Validation and review coverage

Commands were run from `dotnet/` during the review. The results below are historical observations of that working-tree snapshot; they were not rerun merely to save this document.

### App architecture tests

```sh
dotnet test tests/Pencil2.App.Tests/Pencil2.App.Tests.csproj --no-restore --filter "FullyQualifiedName~Architecture" --verbosity minimal
```

Result: **29 total; 27 passed; 2 failed; 0 skipped.**

Failures:

1. `MvvmArchitectureTests.NoDirectToolkitCommandConstruction`: eight direct command constructions in `DashboardViewModel.cs`.
2. `XamlDesignRulesTests.AppXamlStaysWithinTheDesignRuleAllowlist`: one font-size literal and seven off-scale spacing values in `DashboardView.xaml`.

The App and its referenced production projects compiled successfully during this run. The overall test command failed because of the two test failures.

### Selected card/profile application tests

```sh
dotnet test tests/Pencil2.Application.Tests/Pencil2.Application.Tests.csproj --no-restore --filter "FullyQualifiedName~StudentCardQueryTests|FullyQualifiedName~ProfileAnnualAveragesTests|FullyQualifiedName~StudentProfileQueryTests" --verbosity minimal
```

Result: **18 total; 18 passed; 0 failed; 0 skipped.**

These tests do not establish agreement between the two grading paths.

### Limits

- No full test suite or rendered UI walkthrough was performed.
- The grading comparison and August grouping issue were derived from inspected code; no new reproduction tests were added.
- Reviewed naming/function structure, dependency boundaries, duplication, abstraction choices, and error handling in sampled paths.
- This is a targeted review, not an exhaustive correctness or security certification.

## Recommended direction and open decisions

**Centralize business decisions and shared behavioral contracts next. Adding more generic components is not the main need.**

Before implementation, resolve:

1. **Priority:** Correctness first—resource keys, calendar conversion, grading agreement, and holiday validation—or consolidation of command and document paths?
2. **Grading intent:** Are the card’s pooled annual average and the profile’s semester-first average intentionally different, or should they agree for the same records?

Keep behavior changes separate from behavior-preserving cleanup, and do not weaken architecture tests to make the current exceptions pass.
