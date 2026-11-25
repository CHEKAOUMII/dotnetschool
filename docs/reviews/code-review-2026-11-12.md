# Code Review — Dashboard working-tree diff (2026-11-12)

> **Fixed point:** `HEAD` (uncommitted working-tree changes)
> **Diff:** 6 modified files, +1,188 / −250 lines. No commits are included in this review.
>
> Files under review:
> - `dotnet/src/Pencil2.App/Dashboard/DashboardViewModel.cs`
> - `dotnet/src/Pencil2.App/Dashboard/JourneyModels.cs`
> - `dotnet/src/Pencil2.App/Dashboard/StudentDashboardQuery.cs`
> - `dotnet/src/Pencil2.App/Dashboard/Views/DashboardView.xaml`
> - `dotnet/src/Pencil2.UI/Themes/Tokens.xaml`
> - `dotnet/tests/Pencil2.App.Tests/DashboardTests.cs`
>
> **Spec source:** No dedicated issue or specification file exists for this dashboard change. The available evidence is the dashboard module contract, school-architecture decisions, fundamentals fixes, glossary, and existing tests. The originating requirements therefore cannot be fully reconstructed.

---

## Standards

1. **Hard violation — documented MVVM command standard**
   `dotnet/src/Pencil2.App/Dashboard/DashboardViewModel.cs` constructs eight `RelayCommand` / `RelayCommand<T>` instances directly. `docs/dotnet-migration/decisions.md` (`D-EH6`) and `MvvmArchitectureTests.NoDirectToolkitCommandConstruction` prohibit direct toolkit command construction outside the guarded command factory.
   **Verified:** the architecture test fails, reporting all 8 constructions in this file.

2. **Hard violation — documented XAML design-token rules**
   `dotnet/src/Pencil2.App/Dashboard/Views/DashboardView.xaml` introduces one literal `FontSize` and seven margin/padding values outside the documented spacing scale. `XamlDesignRulesTests` fails because there is no allowlist entry for this file.
   **Verified:** the architecture test reports R3 (1 violation) and R6 (7 violations).

3. **Hard violation — mandatory behavior-change decision record**
   `docs/dotnet-migration/school-architecture-plan.md` and `fundamentals-fixes-plan.md` require every behavior change to receive a decision entry in `docs/dotnet-migration/decisions.md`, with user-visible changes documented in `status.md`. This diff adds timetable-derived ratios, age thresholds, crowding labels, zero-risk compaction, and visual changes without either update.
   **Finding:** no corresponding decision/status/documentation update exists in the diff.

4. **Judgement call — duplicated filtering and rebuilding logic**
   `DashboardViewModel` repeats level-selection, snapshot lookup, and age/ratio rebuilding in `ReapplyCurrentSnapshot`, `GetCurrentRatios`, `GetCurrentAges`, `RebuildSubjectRatios`, and `RebuildAgeBars`. This is a likely **Duplicated Code** smell and makes the behavior harder to test consistently.

5. **Judgement call — mutable primitive mode strings and magic thresholds**
   `DashboardViewModel` uses `"all"`, `"students"`, `"teachers"`, and hard-coded thresholds such as `36`, `32`, `150`, and `220`. These are **Primitive Obsession** and **Mysterious Name** smells; named domain types or constants would make the meaning and validation explicit.

6. **Judgement call — overloaded view-model responsibility**
   `DashboardViewModel` now contains snapshot selection, age calculations, subject-ratio presentation rules, risk-state presentation, formatting, and command state. This is a **Divergent Change** smell: future changes to age rules, subject ratios, or risk presentation all converge on one file.

7. **Judgement call — broad view/XAML growth**
   `DashboardView.xaml` adds 512 lines and contains repeated filter/header/grid structures. The repeated layouts may be a **Duplicated Code** smell and would benefit from reusable templates or controls where WPF semantics allow.

8. **Judgement call — feature envy in dashboard query**
   `StudentDashboardQuery` reaches deeply into timetable activities, section labels, aliases, teacher identities, and student records to derive subject metrics. The subject-assignment aggregation may belong closer to timetable/teacher data, reducing dashboard-specific coupling.

No tooling-enforced analyzer findings were included beyond the two architecture tests above. The focused dashboard test passed; the combined dashboard/architecture test run exceeded the command timeout.

---

## Spec

1. **Missing or partial requirements — source specification**
   The available plans do not explicitly specify the new dashboard behavior: subject student share, subject teacher ratios, level cross-filtering, over-age thresholds, crowding badges, compact zero-risk presentation, or the `RadiusPill` change.
   **Spec line:** `school-architecture-plan.md`: "Scope stays tight. Do not refactor beyond the task."
   **Finding:** the change introduces substantial behavior without an originating acceptance specification or recorded owner decision.

2. **Wrong or unverified implementation — age threshold semantics**
   The dashboard now uses different maximum normal ages for `"secondary_qualifiant"` and other cycles, then labels older students as over-age. The supplied specifications do not define these cycle-specific thresholds or the educational meaning of the boundary.
   **Spec line:** `GLOSSARY.md`: "Current school year — السنة الدراسية الحالية" and "Data school year — سنة البيانات" distinguish date/year contexts, but provide no age-threshold rule.
   **Finding:** the implementation may be behaviorally plausible, but it is not grounded in the available spec.

3. **Wrong or unverified implementation — subject-ratio data semantics**
   The new query aggregates students and teachers from timetable activities, excludes a hard-coded subject list, and derives student share percentages. The available specification only describes dashboard metrics generally and says the previous ratio adapter was unavailable; it does not define exclusion rules, duplicate-section handling, teacher counting, or whether a student enrolled in multiple sections may be counted multiple times.
   **Spec line:** `docs/dotnet-migration/decisions.md`: `D-HP14` migrates the dashboard to guarded commands; it does not specify these metric semantics.
   **Finding:** the new test demonstrates one happy path but does not validate duplicate sections, multiple teachers, unmatched sections, shared students, or malformed timetable data.

4. **Scope creep relative to the available specification**
   The diff changes UI behavior, adds subject metrics, adds level filtering, changes risk-card behavior, changes token geometry, and adds test coverage in one uncommitted change.
   **Spec line:** `school-architecture-plan.md`: "Scope stays tight. Do not refactor beyond the task. Note anything else under 'Follow-ups'."
   **Finding:** these are several independently testable behavior changes rather than a single documented task.

5. **Potentially incorrect empty/error behavior**
   `StudentDashboardQuery` silently swallows all exceptions from `ISubjectAliasStore.ListByCycleAsync` and falls back to raw subject names. The available error-handling decisions require unexpected failures to be surfaced through the unified reporting policy rather than silently ignored.
   **Spec line:** `decisions.md`, `D-EH7`: "Every UI-reaching catch block logs through the unified error policy and displays policy text instead of raw internal exception messages."
   **Finding:** alias-resolution failures can silently degrade dashboard results with no diagnostic or user-visible indication.

6. **Potentially incorrect presentation rule**
   `SubjectRatioItem` falls back to `PrimaryMetricText = totalPerTeacherText` whenever `StudentCount == 0`, even in student-share mode. That can display a teacher ratio under the "students by subject" title.
   **Spec line:** the module README says the dashboard exposes "executive metrics, student demographics, and school-year journey statistics"; it does not authorize presenting teacher ratios as student-share metrics.
   **Finding:** the fallback conflates two distinct metrics.

7. **Missing focused coverage for important diff behavior**
   The new test covers a single timetable fixture with two subjects, one teacher per subject, and a happy-path level filter. It does not cover alias lookup failure, invalid timetable JSON, unmatched sections, duplicate activity references, multiple teachers, empty ratios, or the exact over-age thresholds.
   **Spec line:** `fundamentals-fixes-plan.md`, Task 1: "Test first" and "Done means" require the named behavior to be verified by tests.
   **Finding:** the implementation is only partially verified against the behavior it introduces.

---

## Verification evidence

| Check | Result |
|---|---|
| `XamlDesignRulesTests.AppXamlStaysWithinTheDesignRuleAllowlist` | **FAILED** — R3: 1 FontSize literal, R6: 7 off-scale Margin/Padding in `DashboardView.xaml` |
| `MvvmArchitectureTests.NoDirectToolkitCommandConstruction` | **FAILED** — 8 direct command constructions in `DashboardViewModel.cs` |
| `DashboardTests.HomePageComputesSubjectRatiosFromTimetableAndCrossFiltersByLevel` | **PASSED** (28 s) |
| `git diff --check HEAD` | **PASSED** (no whitespace errors) |
| Combined `DashboardTests + XamlDesignRulesTests + MvvmArchitectureTests` | **TIMEOUT** at 120 s |

---

## Summary

- **Standards:** 3 hard findings and 5 judgement calls. The worst is the failing MVVM command-standard / architecture check.
- **Spec:** 7 findings, all unresolved because no dedicated specification exists. The worst is the undocumented combination of silent alias failures and semantically ambiguous subject-ratio fallback.
- The two axes are reported separately by design: the change can pass one axis while failing the other.