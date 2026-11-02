# 03 StudentProfileQuery read model

Status: resolved
Blocked by: 01
Spec: ../spec.md §2, §5

## What

Add `Pencil2.Application/Profile/StudentProfileQuery.cs` (`IStudentProfileQuery`,
`[ReadOnlyOperation]`). It returns one `StudentProfileDto` for
(student code, school year), scoped to the cycle selected in the shell header (`IActorProvider.Current.CycleCode`, D-SP8). The query takes no cycle parameter:

- Identity: the `StudentDto` fields used by the header and the personal info
  card.
- Quick stats: term 1, term 2 and general averages from
  `StudentAverages.ComputeStudentAverages` with the active rule set; the
  incomplete flag; the distinct subject count; justified and unjustified hours.
- Grades: per-subject official average plus grades grouped by semester.
- Absences: totals plus a monthly breakdown. Use `Domain/Absences/AbsenceMonth.cs`
  and map each month to its calendar year from the school year (port of
  `absenceMonthKey` / `absenceCalendarYear`).
- History: one entry per school year from `students` rows for the code
  (only years in the header-selected cycle; other-cycle years are omitted, D-SP5). Add `IStudentRepository.ListEnrollmentsByCodeAsync`
  instead of looping `GetByCodeAsync` per year.
- Annual subject averages for `RiskInputsBuilder` and `GuidanceAnalysis`
  (D-SP9): the mean of each subject's term averages, or the single term when
  only one exists. Expose per-term subject averages from `StudentAverages`
  rather than copying its private `BuildSubjectAverages`.
- The general average is `ComputeStudentAverages(...).General` (D-SP9), not
  the card's pooled average.

Extract the dedup, grouping and semester-chip code from `StudentCardQuery`
into a shared helper used by both queries. The student card output must not
change.

Each source degrades on its own, as `StudentCardQuery` already does: a
missing store gives an "unavailable" flag, not an exception.

## Acceptance

- Unit tests: term averages, incomplete rule set, monthly grouping across
  the September–December / January–June split, history ordering.
- D-SP9 test: equal coefficients, A = 10 in both terms, B = 20 in term 1
  only gives term 1 = 15, term 2 = 10, general = 12.5. Annual subject
  averages are A = 10, B = 20.
- Existing `StudentCardQuery` tests are unchanged and pass.

## Comments

The existing StudentCardQuery computes its general average by averaging each subject over all grades, then weighting subjects. StudentAverages.ComputeStudentAverages instead computes each semester's weighted average and averages the two terms. These differ when subject coverage differs between semesters. For example, with equally weighted subjects A=10 in both terms and B=20 in term 1 only, the card gives 15 while ComputeStudentAverages gives 12.5. Which value should the profile show? The ticket requires both ComputeStudentAverages and equality with the unchanged card for the same data.

Answer (owner, 2026-10-30, D-SP9): the profile shows the mean of the two semester averages from `ComputeStudentAverages` (12.5 in the example). Do not match the card. Leave `StudentCardQuery` unchanged; aligning it is a separate follow-up. The ticket text and acceptance are updated.


## Answer

- Added `Pencil2.Application/Profile/StudentProfileQuery.cs` and shared `Students/StudentGradeGrouping.cs`; updated `Students/StudentCardQuery.cs`, `Grades/StudentAverages.cs`, `Students/StudentPorts.cs`, `Infrastructure/Repositories/EfStudentRepository.cs`, and app composition.
- Added `ProfileAnnualAveragesTests` for D-SP9 and `StudentProfileQueryTests` for semester and subject averages, incomplete rules, selected-cycle history, and monthly absence grouping. Existing student-card tests remain unchanged and pass.
- `dotnet build Pencil2.sln -c Release` passed. `dotnet test Pencil2.sln --no-build -c Release` passed: 53 domain, 1375 application, 604 infrastructure, and 719 app tests.
- Manual page verification is deferred to ticket 07; no page UI is included in this ticket.
