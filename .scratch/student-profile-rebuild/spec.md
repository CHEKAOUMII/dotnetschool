# Spec: Rebuild the student profile (الملف التربوي للتلميذ)

Status: ready-for-agent
Source UI: `D:\Projects\gestionScholaire3\student-profile-prototype.html`
Source logic: `D:\Projects\gestionScholaire3\js\pages\student-profile.js` (221 KB),
`js/student-risk.js`, `js/bm-scoring.js`, `js/student-averages.js`,
`js/data/student-profile-fields.js`, `js/print-system.js`.
Owning decision: `questions.md` D1 ("student-profile-prototype.html is the real
profile UI, port it").

## 1. Why

The current page (`StudentProfile/Views/StudentProfileView.xaml`) is a shell:

- `IProfileRepository` is registered as `UnavailablePort`
  (`AppComposition.cs` line 207). Every load raises the toast
  "الوحدة غير متاحة بعد: IProfileRepository". There are no EF entities,
  DbSets or migrations for `student_profile_data` or `student_risk_snapshot`.
- The page asks the user to type the student code, year and cycle by hand.
  The cycle box shows the raw code (`secondary_o…`).
- `ComputeRisk` and `ComputeBmScores` are never called, so "مؤشر الخطر" and
  "نتائج المحاور" are always empty, even with data.
- There are no tab editors. The VM stores each tab as raw JSON.
- The page has no identity header, grades, absences, history, guidance
  analysis or printing.

## 2. Target: what the prototype does

| Area | Prototype element | Data source in .NET |
| --- | --- | --- |
| Header | Back, blank tracking card, print preview | Navigation, new print service |
| Profile header | Avatar, name, code, class, badges | `IStudentRepository.GetByCodeAsync` |
| معلومات شخصية | Birth date/place, gender, level, status, registration type | `Student` entity |
| إحصائيات سريعة | Term 1, term 2, general average, subject count, absence hours | `StudentAverages.ComputeStudentAverages`, `IAbsenceRepository` |
| المسار الدراسي | One row per school year with the class | `students` rows across years (no API yet) |
| Tab: النتائج الدراسية | Per-subject averages, grades per semester | `IGradeStore.ListByStudentAsync`, `StudentCardQuery` logic |
| Tab: الغياب والتوجيه, panel 1 | Justified/unjustified hours and monthly breakdown | `IAbsenceRepository.GetByStudentCodeAsync`, `AbsenceMonth` |
| Tab: الغياب والتوجيه, panel 2 | Stream, 5 literary and 3 science averages, alignment gauge, notes | `guidance` tab + grades (auto-link) |
| Tab: الاقتصادي والاجتماعي | Two panels, radio groups, counters, checkbox groups, risk chips, notes | `economic` + `social` tabs |
| Tab: الجانب الصحي والنفسي | Health panel + psych panel (1–5 scales, symptom chips) | `health` tab (holds both) |
| Tab: المتابعة والتدخل | Guardian, counters, last contact, action chips, interview/plan notes, next date | `followup` tab |
| Tab: مؤشر الخطر | Composite bar 0–100, facts, triggering-axis badge, preliminary marker, axis breakdown, active flags, recommendation | `StudentRiskEngine`, `BmScoringEngine`, `student_risk_snapshot` |

Every field key in the prototype already exists in `ProfileTabs.Allowlist`
(`Pencil2.Domain/Profile/ProfileTabs.cs`), so the storage contract does not
change.

## 3. What already exists and is reused

- `ProfileTabService`: authorization, cycle check, closed-year guard,
  sanitizer. Tests: `ProfileTabServiceClosedYearTests`.
- `StudentRiskEngine.Compute` and `BmScoringEngine` with tests
  (`BmScoringEngineTests`, `RiskThresholdTests`).
- `StudentAverages.ComputeStudentAverages` (term 1, term 2, general) and
  `SubjectAveraging`, `BranchDetection`, `IStageRuleSetStore`.
- `StudentCardQuery`: dedup, subject grouping, per-semester chips and
  absence-hour totals. Extract the shared parts, do not copy them.
- UI kit: `ui:PageScaffold`, `ui:StateView`, `ui:FormField`, `ui:InfoBar`,
  `ui:StatCard`, `Ui.Card`, `Ui.Chip.*`, `Pencil.*` brushes.
  `StudentCardDialog.xaml` already has the avatar header and grade chips.
- Print: the FlowDocument + `PrintDialog` pattern
  (`Students/StudentListPrintService.cs`). `IReportRenderer` is still
  unavailable, so it is not used.

## 4. Decisions (resolved 2026-10-30, ticket 01)

Recorded in `docs/dotnet-migration/decisions.md` as D-SP1…D-SP8.

| # | Decision |
| --- | --- |
| Q1 / D-SP1 | One EF table `student_profile_data` with `cycle_code NOT NULL`. The importer merges legacy v1 and v2 (v2 wins) and fills a missing `cycle_code` from the student's enrollment that year. |
| Q2 / D-SP2 | `IProfileRepository` becomes async (`ListTabsAsync`, `SaveTabAsync`, `SaveRiskSnapshotAsync`). The VM drops its `Task.Run` wrappers. |
| Q3 / D-SP3 | The risk snapshot is written only after a "حفظ الكل" in which every tab saved. No auto-save on edit, no write on load. A closed year disables "حفظ الكل". |
| Q4 / D-SP4 | The "علامات الخطر النشطة" chips are read-only, derived from the tabs and layer-1 criteria (port of `bmAutoRiskFromTabs`). Not persisted. |
| Q5 / D-SP5 | The risk indicator uses the current school year only and covers both semesters (annual averages, whole-year absences). With only semester 1 graded, it is shown as preliminary. The history timeline shows only school years in the cycle selected in the header. |
| Q6 / D-SP6 | Every tab uses the existing `Capability.ProfileWrite`. Per-category access stays in ticket 10. |
| Q7 / D-SP7 | Guidance feeds the risk indicator: new axis F "التوجيه", score = 100 − alignment between the current stream and the subject averages. Qualifiant cycle only; otherwise its weight is shared over A–E. Proposed weights A .25, B .25, C .15, D .15, E .10, F .10 (pending owner confirmation). The orientation module itself (choices, decisions) stays out of scope. |
| D-SP8 | The cycle (and school year) are the ones the user already selected in the shell header. The page has no cycle or year input; navigation passes only the student code. Changing the header reloads the same student in the new context, or shows the picker if the student is not enrolled there. |

## 5. Architecture

```
StudentProfileView (XAML, RTL)
 └─ StudentProfileViewModel  (PageViewModel, IDirtyAware, receives a navigation parameter)
     ├─ HeaderVM / QuickStats / Timeline       ← StudentProfileQuery (read-only)
     ├─ GradesTabVM, AbsenceTabVM              ← StudentProfileQuery
     ├─ GuidanceTabVM                          ← guidance tab + GuidanceAnalysis (pure)
     ├─ EconomicTabVM, SocialTabVM,
     │  HealthTabVM, FollowupTabVM             ← ProfileTabService (typed ⇄ JSON)
     └─ RiskTabVM                              ← RiskInputsBuilder → StudentRiskEngine, BmScoringEngine
Application
 ├─ StudentProfileQuery (new)   identity, averages, absences, monthly, history
 ├─ RiskInputsBuilder (new)     port of collectRiskInputs + bmAutoRiskFromTabs, plus axis F from GuidanceAnalysis
 ├─ GuidanceAnalysis (new)      port of buildGuidanceSubjectAverages, mapBranchToGuideStream,
 │                              updateGuidanceAnalysis (qualifiant-only gate)
 └─ ProfileTabService (exists)
Infrastructure
 └─ EfProfileRepository (new) + entities + migration 0014
```

Typed tab VMs replace raw `TabJson`. Each VM exposes bindable properties and
`ToJson()` / `Load(json)` using the allowlist keys. The option catalogs
(values and Arabic labels such as `good/avg/poor/vpoor` → ميسور/متوسط/هش/فقر
مدقع) move to `Pencil2.Domain/Profile/ProfileFieldOptions.cs`. The catalog
values must match the strings `BmScoringEngine` and `StudentRiskEngine`
already test against. A unit test checks this.

## 6. Work breakdown

| Ticket | Title | Blocked by |
| --- | --- | --- |
| 01 | Resolve profile rebuild decisions Q1–Q7 | — |
| 02 | Profile data layer: entities, migration, `EfProfileRepository`, DI | 01 |
| 03 | `StudentProfileQuery` read model | 01 |
| 04 | Field catalogs and typed tab view models | 01 |
| 05 | Risk and axis wiring (adds axis F) with snapshot policy | 02, 03, 04, 06 |
| 06 | Guidance analysis port | 03, 04 |
| 07 | Profile page UI rebuild | 03, 04, 05, 06 |
| 08 | Navigation, student picker and entry points | 07 |
| 09 | Print preview and blank tracking card | 07 |
| 10 | Per-category tab access (D-SA7 Task 16) | 07, Task 17 owner sign-off |

Tickets 02, 03 and 04 can run in parallel after 01. Ticket 06 must land before 05, because axis F uses its result. When ticket 02 lands, the
page appears in the sidebar on its own (D-RF1, `ModuleAvailability`).

## 7. Acceptance criteria (whole feature)

1. Opening "عرض الملف الكامل" from the students list or the student card shows
   that student with no manual code, year or cycle input. No
   `MODULE_NOT_AVAILABLE` toast appears.
2. Opening the page from the sidebar shows a student picker. It does not show
   an empty form.
3. The header, personal info, quick stats and timeline match the student
   card's numbers for the same student and year (the same averaging code
   path).
4. Every prototype field round-trips: edit, save all, reload, same values. The
   saved JSON contains only allowlisted keys.
5. The risk tab shows the composite score, level, the six-axis breakdown
   (including التوجيه), derived flags and recommendation right after load, and
   recomputes on every edit. It uses the current year only, over both
   semesters.
6. In a closed school year, the tabs are read-only, saving is disabled with
   an explanation, and no snapshot write is attempted.
7. Leaving with unsaved edits prompts (D-RF15) on every exit path.
8. The guidance panel auto-fills from grades. It shows the qualifiant-only
   notice for other cycles.
9. Print preview and the blank tracking card print RTL A4 with the school
   letterhead.
10. Light and dark themes both keep the five tinted panels distinct
    (blue, teal, amber, green, purple).

## 8. Out of scope

- Orientation module (`student_orientation`, choices 1–3, decisions).
- Stage transitions (`IStageTransitionRepository`).
- Discipline penalties and scheduled hours inputs to axis B. Legacy leaves
  them undefined too.
- Student photo upload. The avatar uses initials, as in the student card.

## 9. Risks

- The JS engines and the C# ports may disagree on value strings, which would
  silently give zero scores. Ticket 04 adds the catalog-vs-engine test.
- `StudentsListViewModel.NavigateToProfileAsync` casts
  `CurrentViewModel` and sets three properties. Changing the VM API breaks it
  and `StudentProfileViewModelTests`. Ticket 08 replaces this with a parameter.
- The new tables must join the student soft-delete cascade (D-RF13) and the
  year-clear path (`IStudentRepository.SoftDeleteByYearAsync` already
  promises this).
- Health and psych notes are sensitive. Keep them out of logs, CSV, search
  and dashboards (Task 16 guard tests).

## Comments
