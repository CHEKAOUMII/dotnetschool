# Plan A verification — Low findings SF17–SF27 and cross-document claims

- **Target:** `docs/software-fundamentals-fixes-plan.md` (untracked, 452 lines), §1 rows SF17–SF27 and its Source block.
- **Tree:** `D:\Projects\dotnetschool` working tree, 2026-10-31. Read-only verification; no build/tests run.
- **Verdicts:** CONFIRMED (path + line + substance, ±5 lines) · CONFIRMED-SUBSTANCE (real defect, cited line wrong/drift >5) · PARTIAL · FALSE · UNVERIFIABLE.

## Result summary

| Part | CONFIRMED | CONFIRMED-SUBSTANCE | PARTIAL | FALSE | UNVERIFIABLE |
|---|---|---|---|---|---|
| 1 — SF17–SF27 (11 claims) | 8 | 1 (SF17) | 1 (SF25) | 1 (SF24) | 0 |
| 2 — cross-document (23 claims) | 19 | — | 1 (F20 mapping) | 2 (Source-block file; F5↔Task 1/2) | 1 (provenance) |

---

## Part 1 — SF17–SF27

| ID | Cited location (location verdict) | Substance verdict | Final |
|---|---|---|---|
| SF17 | `Pencil2.Application/Students/StudentCommands.cs:178-181` exact ✓; `Pencil2.Infrastructure/Repositories/EfStudentRepository.cs:1000-1004` ✗ — that range is `EscapeLike` tail + `StampNormalizedName`; the drop site is `:972-978` (drift 28) | Real. `StudentStatusCodes.Parse` accepts `"inactive"` (`Domain/Students/Student.cs:59`) but `Valid` excludes it (`Student.cs:35-36`); `ApplyField` `case "status": if (value is string status && StudentStatusCodes.IsValid(status))` silently skips it; `UpdateFieldsAsync` returns `1` unconditionally (`EfStudentRepository.cs:459`); command returns `(true, null, updated)` (`StudentCommands.cs:183-184`) | **CONFIRMED-SUBSTANCE** |
| SF18 | `Pencil2.Application/Teachers/StaffService.cs:79` exact ✓: `: _schoolYears?.GetActiveAsync(ct).GetAwaiter().GetResult();` | Real; dormant confirmed — repo-wide grep for `StaffRecordsService` finds only its declaration/ctor + 2 test files, no production caller/DI | CONFIRMED |
| SF19 | `Pencil2.Infrastructure/Importer/ElectronDbImporter.cs:216-219` and `:240-243` exact ✓: two `catch (Exception)` blocks containing only "Best-effort…" comments; calls at `:175-176` are post-commit | Real | CONFIRMED |
| SF20 | `Pencil2.App/Grades/GradesViewModels.cs:207-210` exact ✓: `catch (Exception) { StatusMessage = "تعذر حفظ النتائج؛ لم يتم حفظ أي تغيير"; }` — no log, no reference id, no `DescribeError` | Real; grep of all `catch (Exception)` in `Pencil2.App` shows this is the only save-path catch not routed to `ReportError`/`DescribeError`/`ErrorPresenter` (other bare catches are advisory/post-commit, e.g. `ImportCenterViewModel.cs:1273,1291`) | CONFIRMED |
| SF21 | `GradesViewModels.cs:114-124` exact ✓ (row built with Id/StudentCode/Subject/Semester/Grade only); `Grades/Views/GradesSheetsView.xaml:90` exact ✓ `<DataGridTextColumn Header="الاسم" Binding="{Binding StudentName}"` | Real: `GradeRowViewModel.StudentName` declared at `:21` but never assigned (grep: only declaration at `GradesViewModels.cs:21`, other hits are `StudentResultRow`/import DTOs); `GradePage.Rows` are `GradeRecord`, which has no name | CONFIRMED |
| SF22 | `Pencil2.Infrastructure/Data/StaffAttendanceRecordEntityConfiguration.cs:28-33` exact ✓: `v => AttendanceTypeCodes.Parse(v) ?? AttendanceType.Absence` (`:30`) and `AbsencePeriodCodes.Parse(v) ?? AbsencePeriod.FullDay` (`:33`) | Real: `Parse` returns `null` for unknown text (`Domain/Staff/StaffEnums.cs:27-46,72-96`), so unknown stored text silently becomes Absence/FullDay | CONFIRMED |
| SF23 | `Pencil2.Infrastructure/Audit/AuditReader.cs:168` exact ✓ `long.TryParse(entityId, …)`; `:227` exact ✓ `Expression.Constant("Id", typeof(string))` | Real: numeric single-`Id` assumption (also `FindPrimaryKey()!.Properties[0]` at `:184`), so code/composite-key lookups cannot restore | CONFIRMED |
| SF24 | `Pencil2.Domain/Grading/StageRuleEntities.cs:100` = `public double? Grade { get; set; }` ✓; `Pencil2.Application/Grades/StudentAverages.cs:97` = `({ } t1, { } t2) => GradeValues.Round2((t1 + t2) / 2)` ✓ | **Not real as stated.** `GradeValues.Round2` is half-up, not banker's: `Math.Floor(value * 100 + 0.5) / 100` (`GradeValues.cs:47`). Computed with IEEE doubles: 10.10 and 10.15 are the doubles 10.09999999999999964… and 10.15000000000000036…; their sum is exactly 20.25, /2 = 10.125; `Floor(10.125*100+0.5)=1013` → **10.13**. The final average already rounds through `Round2`. Golden fixture `dotnet/fixtures/golden/student-averages.json:410-415` pins `round2(10.125) → 10.13`. (The figure 10.12 is what .NET prints for raw 10.125 with `ToString("F2")` — but the cited path rounds first.) Consequence: Task 16's "(10.10+10.15)/2 → 10.13" test already passes; it cannot fail-first | **FALSE** |
| SF25 | `Pencil2.App/ImportCenter/ImportCenterViewModel.cs:1225-1234` exact ✓ (success branch sets `ChangesConfirmed=false`, toast, refresh, `StatusKey`, `FailureMessage`; does **not** clear `Review`/`_stageToken`) | Real but conditional: `ClearBatch` clears both (`Batch.cs:435,437`); after success a retry reaches `ImportStageStore.Claim`, which returns `ALREADY_COMMITTED` for a `Committed` stage (`ImportStageStore.cs:96-99`), surfaced as an error toast (`ImportCenterViewModel.cs:1245`). Caveat: for imports where `RequiresChangeConfirmation` is true (grade diffs / explicit-review warnings), `:1227` resets `ChangesConfirmed`, so Commit is disabled until the user re-confirms; the button auto-re-enables only when confirmation is not required (e.g. no-diff students/FET imports) | **PARTIAL** |
| SF26 | `Pencil2.App/Services/Session.cs:212-215` exact ✓: bare `catch { }` with only a comment | Real: every other fallback in the file logs/classifies (`:206-209` StudentValidationException; `:241-244`, `:256-259` `Log.Warning`); this is the only bare catch | CONFIRMED |
| SF27 | `Students/StudentMovementsViewModel.cs:65` exact ✓ `DateTime.UtcNow`; `Students/StudentsStatusViewModel.cs:131` exact ✓ `DateTime.UtcNow`; `Students/StudentsListViewModel.cs:521` exact ✓ `DateTime.Now` | Real (three sites; UtcNow local-date pre-fill genuinely yields the previous date for UTC+ offsets after local midnight) | CONFIRMED |

### SF17 detail (the only Part-1 line defect)

Cited second site is wrong but the defect is real and worse than drift: `EfStudentRepository.cs:972-978`:

```csharp
case "status":
    if (value is string status && StudentStatusCodes.IsValid(status))
    {
        student.Status = StudentStatusCodes.Parse(status);
    }
    break;
```

`"inactive"` fails `IsValid` (`Student.cs:35-36`), so the assignment is skipped with no error; `UpdateFieldsAsync` still `return 1;` (`:459`), so the JSON caller sees success with `Updated: 1` (as Plan A says).

## Part 2 — cross-document claims

### 2.1 The Source-block citation (decisive)

**Plan A lines 12-14** says: "`docs/reviews/code-review-2026-10-31.md` (the school-architecture diff review). Overlaps are cross-referenced per task: that review's F1 = SF18, its F20 = the delete half of SF12, and its F5 (closed-year grade sheet left editable) …". **The file is wrong.**

- `docs/reviews/code-review-2026-10-31.md:1` — "**# Full-codebase code review — 2026-10-31**"; `:4` scope "the whole `dotnet/` solution (~824 C#/XAML files)"; `:20` "**Finding IDs: `S-nn` = Standards, `P-nn` = Spec.**" No `F1`/`F5`/`F20`/`R3`/`C2` occurs anywhere in it (grep: 0 matches).
- `docs/code-review-school-architecture-diff-2026-10-31.md:1` — "**# Code review — school-architecture diff (Tasks 1–9)**" — this is the document whose title matches Plan A's parenthetical, and it contains every cited ID: `F1` row `:23` (`StaffService.cs:79` `GetAwaiter().GetResult()`), `F5` row `:27` ("Read-only decision reaches the user only as a status message; the grid and Save button stay editable/enabled for a closed year"), `F20` row `:41` ("Grade delete is id-only and never compares the fetched record's cycle…"), cluster `C2` `:125` ("School-year format validation (5 sites, divergent)"), recommendation `R3` `:138` ("One school-year validator").

**Is it a naming ambiguity?** No — it is a wrong-document citation: the named file cannot produce the cited ID family. But it is **not fabrication**: all cited findings exist verbatim in the diff-review doc. A third persisted review, `docs/reviews/software-fundamentals-review-2026-10-31.md`, also uses `F*` IDs (F1 = backup rotation) and `L*` IDs (L1 = `StaffService.DeleteAbsence` sync-over-async), so "F1" now has three candidate referents; the filename must be fixed, not just the ID.

Sub-claim verdicts inside the Source block:

| Sub-claim | Verdict | Evidence |
|---|---|---|
| F1 = SF18 | CONFIRMED mapping (in the diff review) | diff review `:23`, `:68-71`; same defect, same line |
| F5 = "closed-year grade sheet left editable" | CONFIRMED mapping (in the diff review) | diff review `:27`, `:48-50` |
| F20 = "the delete half of SF12" | **PARTIAL** | diff review F20 (`:41`, `:64-66`) is the missing **actor-cycle check** in `EfGradeStore.DeleteAsync` (`:278-290`), not the audit/soft-delete gap that is SF12. Plan A Task 8's prose is correct ("the same DeleteAsync also gains the actor-cycle check"); only the Source-block summary conflates the two |
| F5 "finished by Task 1/2 work" | **FALSE** | F5's fix is already present uncommitted in the working tree — `GradesSheetsView.xaml:83 IsReadOnly="{Binding IsReadOnly}"` plus `CanSave` — and the diff review records it as **R5** ("Commit the read-only XAML…", `:140`). Plan A Tasks 1–2 changes (dirty rows, `DescribeError`, `StudentName`, dirty guards) never touch the grade grid's `IsReadOnly`/`CanSave` |
| R3/C2 = five-validator consolidation | CONFIRMED (in the diff review) | diff review C2 `:125` ("5 sites"), R3 `:138` |

### 2.2 decisions.md, SF-ID provenance

| Claim | Verdict | Evidence |
|---|---|---|
| `docs/dotnet-migration/decisions.md` has no `D-SF` entries | CONFIRMED (absence) | grep of decisions.md for `D-SF`: 0 matches. It has D-HP1–D-HP16 (`:42-230`) and D-EH1–D-EH7 (`:232-306`) — the cited style exists |
| No persisted review doc anywhere contains Plan A's SF1–SF27 IDs | CONFIRMED | repo-wide grep `\bSF\d+\b`: all matches are in `docs/software-fundamentals-fixes-plan.md` itself; the only other `D-SF` hits are the competing plan `docs/dotnet-migration/fundamentals-fixes-plan.md` (`D-SF1`–`D-SF8`, different content) |
| Provenance "five-agent review … this conversation" | UNVERIFIABLE | no persisted artifact (as claimed). Note the repo does contain one persisted fundamentals review (`docs/reviews/software-fundamentals-review-2026-10-31.md`, "Four parallel investigations", F/L IDs) which is the source of the *other* plan |

**Collision risk for the Lead:** Plan A's decision namespace `D-SF1`–`D-SF14` duplicates the prefix already defined differently in `docs/dotnet-migration/fundamentals-fixes-plan.md` (`D-SF1` = backup order/retention there; `D-SF1` = dirty-row grade save here). If both plans land their ground rule 5 (`D-SFn:` lines in decisions.md), IDs collide. Plan A reused review-fixes-plan's format but not its `D-RF` prefix.

### 2.3 Claimed repo infrastructure

| Claim | Verdict | Evidence |
|---|---|---|
| `docs/dotnet-migration/review-fixes-plan.md` exists; ground-rule/task format reused | CONFIRMED | `:11` "## Ground rules (every task)" (1–7, incl. `:23` "`D-RFn:` line … same style as the D-HP and D-EH entries"); tasks use `### Task N:` + `**Changes:**` / `**Tests:**` / `**Done when:**` (e.g. `:102`, `:200-209`) |
| decisions.md D-HP/D-EH entries in cited style | CONFIRMED | `:44` "D-HP1: Changing the admin password…"; `:234` "D-EH1: user-facing failures derive from…". D-EH7 (`:294-306`) is the error-presentation policy SF20 violates |
| status.md exists | CONFIRMED | `docs/dotnet-migration/status.md:1` "# Implementation status (what is real vs. not yet built)" |
| `BulkWriteAllowlistTests` exists / source-scan pattern | CONFIRMED | `dotnet/tests/Pencil2.Infrastructure.Tests/Data/BulkWriteAllowlistTests.cs:90-96` — `Regex` + `Directory.EnumerateFiles(sourceRoot, "*.cs", …)` over an allowlist |
| `MvvmArchitectureTests` exists / architecture scan | CONFIRMED | `dotnet/tests/Pencil2.App.Tests/Architecture/MvvmArchitectureTests.cs:11-40` — regex source scans (no direct toolkit commands, no raw `ex.Message`, etc.) |
| `SchoolYearsMigrationTests` is the migration-0013 upgrade pattern | CONFIRMED | `dotnet/tests/Pencil2.Infrastructure.Tests/Data/SchoolYearsMigrationTests.cs:15-54` — migrate to `0012`, assert table absent, `MigrateAsync()` to `0013`, assert table/applied/reversible |
| `LocalizationParityTests` exists | CONFIRMED | `dotnet/tests/Pencil2.App.Tests/Resources/LocalizationParityTests.cs:11-25` (fr satellite parity) |
| `PageRegistrations.cs` exists; unresolved-worklist page **not** registered | CONFIRMED | `dotnet/src/Pencil2.App/Navigation/PageRegistrations.cs:35-72` lists 30 `PageViewEntry`s; no `UnresolvedWorklist` entry (page VM/view exist under `App/UnresolvedWorklist/` but are absent from the registry) |
| `AppComposition.cs:110` parameterless holiday provider registration | CONFIRMED | `dotnet/src/Pencil2.App/Services/AppComposition.cs:110` `services.AddSingleton<IHolidayProvider, ConfiguredHolidayProvider>();` — `ConfiguredHolidayProvider(IEnumerable<DateOnly>? holidays = null)` defaults to an empty set (`Application/Absences/IHolidayProvider.cs:21-24`). Plan text says "parameterless registration … replaced"; the port is `IHolidayProvider` |
| Three `Round2` implementations | CONFIRMED | `Domain/Grading/GradeValues.cs:47` (public static, `Math.Floor(x*100+0.5)/100`); `Application/Profile/StudentRiskEngine.cs:17` and `Application/Profile/BmScoringEngine.cs:354` (both private `Math.Round(x*100, AwayFromZero)/100`) |
| No `FrameworkElement.LanguageProperty.OverrideMetadata` anywhere | CONFIRMED (absence) | grep across `dotnet/`: 0 matches |
| No-FK note at `AbsenceEntityConfiguration.cs:2-4` | CONFIRMED | `AbsenceEntityConfiguration.cs:3` "No FK to students: legacy refs are long-typed/code-based while Student.Id is int…"; same note in `CorrespondenceLetterEntityConfiguration.cs:2-3`; grade/absence/correspondence configs define no `HasOne<Student>` (only StudentMovement/StudentFile/StudentProfileData do) |

---

## Citation defects to fix in Plan A

1. **Source block (`:12`) — wrong review file.** Replace `docs/reviews/code-review-2026-10-31.md` with `docs/code-review-school-architecture-diff-2026-10-31.md`; the former is the full-codebase S-/P- review and contains none of F1/F5/F20/R3/C2. Same fix at `:104` (R3/C2), `:146` (F20), and `:419-420` (F1).
2. **F20 mapping — conflated.** "F20 = the delete half of SF12" should read "F20 = the missing actor-cycle check in the grade delete (complements SF12; Task 8's prose already says this correctly)". The diff review's F20 is not about audit/soft-delete.
3. **F5 / Tasks 1–2 — wrong ownership.** F5's fix is diff-review R5 / the already-written uncommitted XAML (`GradesSheetsView.xaml:83`), not Plan A Tasks 1–2.
4. **SF17 — second citation line drift.** `EfStudentRepository.cs:1000-1004` → `:972-978` (and optionally note `:459` `return 1`).
5. **SF24 — remove or replace the finding.** The cited code rounds the final average half-up through `GradeValues.Round2`; `(10.10+10.15)/2` yields **10.13**, matching legacy golden fixture. Task 16's planned test would pass before the fix (violates its own ground rule 2), and "round through decimal" is not the defect/fix. If the reviewer intended the *display* rounding hazard, the correct evidence is `ToString("F2")` of an unrounded midpoint, not `StudentAverages.cs:97`.
6. **SF25 — narrow the wording.** "Commit button stays enabled after success" only holds when `RequiresChangeConfirmation` is false; the real invariant defect is that `Review`/`_stageToken` survive a successful commit (retry → `ALREADY_COMMITTED`), which Task 16's `ClearBatch`-style reset fixes.
7. **D-SF namespace collision.** `docs/dotnet-migration/fundamentals-fixes-plan.md` already reserves `D-SF1`–`D-SF8`; Plan A's `D-SF1`–`D-SF14` must be re-prefixed (e.g. `D-SFA*`) before any line is appended to `decisions.md`.
