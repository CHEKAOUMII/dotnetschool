# Code review: Pencil2 (`dotnet/Pencil2.sln`) — Simplicity, Quality & Speed

- **Date:** 2026-12-07
- **Verified against:** The working tree on top of `15417f04`, including local changes, with SDK `10.0.404` and .NET 10 project targets. This review updates the report only.
- **Scope:** `dotnet/src/` (`Pencil2.Domain`, `Pencil2.Application`, `Pencil2.Infrastructure`, `Pencil2.UI`, `Pencil2.App`) plus test ratios across `dotnet/tests/` and repository hygiene checks.
- **Review mode:** Read-only code review for correctness, maintainability, simplicity, and performance (`clean-code-guard` Sections A–E; zero source files modified). Complements the 2026-12-06 SQLite database audits ([Phase 1](docs/audits/pencil2-sqlite-phase-1-2026-12-06.md), [Phase 2](docs/audits/pencil2-sqlite-phase-2-2026-12-06.md)) and the 2026-11-17 [NavPerf baseline](docs/audits/pencil2-performance-baseline-2026-11-17.md).

The findings describe the pre-implementation working tree. See [implementation verification](#implementation-verification) for the disposition and current source locations.

### Original codebase footprint (line counts)

These are estimates from the initial review of `dotnet/src` and `dotnet/tests`, excluding `bin/`, `obj/`, and `Migrations/`. The ratios measure test code volume. App tests also exercise controls in `Pencil2.UI`.

| Project | Source C# Files | Source C# LoC | XAML Files | XAML LoC | Test Files | Test LoC | Test : C# Source Ratio |
|---|---:|---:|---:|---:|---:|---:|---:|
| `Pencil2.Domain` | 65 | 4,954 | 0 | 0 | 14 | 1,560 | 0.31 |
| `Pencil2.Application` | 287 | 58,277 | 0 | 0 | 173 | 49,080 | 0.84 |
| `Pencil2.Infrastructure` | 194 | 52,052 | 0 | 0 | 164 | 62,503 | 1.20 |
| `Pencil2.App` | 308 | 80,490 | 66 | 21,326 | 179 | 59,694 | 0.74 |
| `Pencil2.UI` | 32 | 7,208 | 20 | 5,070 | 0 | 0 | 0.00 |
| **Total** | **886** | **202,981** | **86** | **26,396** | **530** | **172,837** | **0.85** |

---

## Summary

The highest-priority grading issue is missing education-level context on the student card and profile. It can prevent a valid coefficient lookup and leave the average unavailable. Exam-count callers also select the active revision independently of effective dates. See [grading findings](#grading-formulas-and-massar-compatibility).

The strongest duplication findings are the extra student-status and compensation queries, Arabic character normalization, and parts of the confirmed-correction audit protocol. The timetable command blocks on a service task, while the current modal implementation resolves that task inline. The quality issue is the interface's implicit dependency on inline completion.

---

## Rechecked findings from the original critical list

- **C1. `[Quality][Medium]` Synchronous waits depend on task completion behavior.** [Timetable editor](dotnet/src/Pencil2.App/Timetable/TimetableTeacherEditViewModel.cs) · [Grade teacher](dotnet/src/Pencil2.Infrastructure/Data/GradeTeacherCorrectionPlan.cs#L591) · [Student file](dotnet/src/Pencil2.Infrastructure/Data/StudentFileCorrectionPlan.cs#L765) · [Student movement](dotnet/src/Pencil2.Infrastructure/Data/StudentMovementCorrectionPlan.cs#L839)
  - Evidence: `Delete()`, bound to `DeleteCommand`, synchronously gets the confirmation task's result on the WPF dispatcher:
    ```csharp
    ConfirmResult confirmation = _messages.ConfirmAsync(request).GetAwaiter().GetResult();
    ```
    The current service invokes the modal dialog inline on the dispatcher and completes its task before returning. A service that returns a pending task whose continuation needs the dispatcher can block the command indefinitely. [ConfirmAsync](dotnet/src/Pencil2.App/Services/Messaging.cs#L150) · [RunOnUi](dotnet/src/Pencil2.App/Services/Messaging.cs#L330)
  - The three correction plans block on different final reads with `CancellationToken.None`. They run before transaction commit through a synchronous validation contract. If that contract becomes async, update both the unit of work and the rule revision publisher, and preserve rollback on failed validation. [Pencil2DbContext.cs](dotnet/src/Pencil2.Infrastructure/Data/Pencil2DbContext.cs#L177) · [EfUnitOfWork.cs](dotnet/src/Pencil2.Infrastructure/Data/EfUnitOfWork.cs#L90) · [RuleRevisionPublisher.cs](dotnet/src/Pencil2.Infrastructure/Data/StageRules/RuleRevisionPublisher.cs#L39)
  - Await confirmation in an async command. Exercise delayed confirmation, cancellation, and repeated invocation.

- **C2. `[Speed][Quality]` Repeated student-year reads and a guard outside the write unit of work** — [StudentCommands.cs:370-379](dotnet/src/Pencil2.Application/Students/StudentCommands.cs#L370-L379)
  - Evidence:
    ```csharp
    foreach (long studentId in items.Select(item => item.StudentId).Distinct())
    {
        Student? student = await _repo.GetByIdAsync(studentId, cycle, ct).ConfigureAwait(false);
        if (student is not null)
        {
            _guard.Require(AcademicWriteIntent.ForYear(Capability.StudentsWrite, student.SchoolYear));
        }
    }

    return await _repo.UpdateStatusBulkAsync(items, cycle, ct);
    ```
    Up to 500 distinct IDs can each trigger a separate guard lookup. The EF write path already batches its entity read and saves once. The application guard and write currently lack a shared unit of work. The EF save still runs the historical-year backstop. [EfStudentRepository.cs](dotnet/src/Pencil2.Infrastructure/Repositories/EfStudentRepository.cs#L754) · [Pencil2DbContext.cs](dotnet/src/Pencil2.Infrastructure/Data/Pencil2DbContext.cs#L135)
  - Scope the lookup by education cycle, batch the data-school-year check, and keep guard and update within one unit of work. Verify mixed years, missing and archived records, duplicate IDs, and existing count and rollback semantics.

- **C3. `[Speed]` Per-context options allocation and per-open connection setup** — [Pencil2DbContextFactory.cs](dotnet/src/Pencil2.Infrastructure/Data/Pencil2DbContextFactory.cs#L125) · [SqliteConnectionFactory.cs](dotnet/src/Pencil2.Infrastructure/Encryption/SqliteConnectionFactory.cs#L58)
  - Evidence: `Pencil2DbContextFactory.CreateDbContext()` rebuilds `new DbContextOptionsBuilder<Pencil2DbContext>()`, calls `BuildConnectionString(_dbPath)`, and allocates `new SqlitePragmaInterceptor(_keyProvider, _encryptionEnabled)` on every lease. Moreover, `SqlitePragmaInterceptor.ConnectionOpened` / `ConnectionOpenedAsync` calls `SqliteConnectionFactory.ApplyKeyAndPragmas(...)` on **every** `ConnectionOpened` event—including pooled connections already keyed and configured—which fetches/zeros the key, invokes `sqlite3_key`, runs all 6 `StandardPragmas` (including `PRAGMA journal_mode = WAL`), and executes `SELECT count(*) FROM sqlite_master;`.
  - Principle violated: Performance (redundant per-query CPU, allocations, and SQLite command round-trips).
  - November NavPerf measured a pooled EF open averaging 0.5 ms and a forced physical encrypted open averaging 592.2 ms in a separate test. Measure options/interceptor allocation independently. Test reuse of immutable options and the interceptor while preserving lazy provider validation. Any connection lifecycle optimization requires proof that key application, validation, and connection-scoped settings still hold after pool reuse, rekey, restore, and wrong-key opens. [NavPerf baseline](docs/audits/pencil2-performance-baseline-2026-11-17.md#L26) · [SQLite audit, phase 2](docs/audits/pencil2-sqlite-phase-2-2026-12-06.md)

- **C4. `[Quality][Simplicity]` Fat repository interface with `NotSupportedException` and silent zero/empty default stubs** — [IAbsenceRepository.cs:91-110](dotnet/src/Pencil2.Application/Absences/IAbsenceRepository.cs#L91-L110)
  - Evidence:
    ```csharp
    Task<MonthlyAbsenceImportResult> ApplyMonthlyBatchAsync(
        string schoolYear, string cycleCode, IReadOnlyList<MonthlyAbsenceWrite> writes, CancellationToken ct = default) =>
        throw new NotSupportedException();

    Task<int> CountAsync(
        string schoolYear, string cycleCode, CancellationToken ct = default) =>
        Task.FromResult(0);

    Task<IReadOnlyList<AbsenceDay>> ListDaysAsync(
        string schoolYear, string cycleCode, string? section, DateOnly? targetDate, CancellationToken ct = default) =>
        Task.FromResult<IReadOnlyList<AbsenceDay>>(Array.Empty<AbsenceDay>());
    ```
    The default range method loads and filters in memory. The registered EF implementation already overrides it and filters by date in SQL. These defaults primarily risk masking incomplete alternative implementations or test doubles. [ServiceCollectionExtensions.cs](dotnet/src/Pencil2.Infrastructure/Data/ServiceCollectionExtensions.cs#L106) · [EfAbsenceRepository.cs](dotnet/src/Pencil2.Infrastructure/Repositories/EfAbsenceRepository.cs#L591)
  - Remove silent defaults where an incomplete implementation could produce a plausible result. Split the repository only where callers have a distinct contract.

- **C5. `[Quality]` Some superseded operations discard unexpected failures**. The daily absence save returns silently on a stale generation. ImportCenter, continuous assessment, and Massar comparison surface failures for the current generation. Keep those generation guards and log unexpected stale failures with redacted operation context. Bootstrap logging deliberately allows startup to continue after logger initialization fails, including configuration failures. Preserve that fallback when adding diagnostic tracing. [DailyAbsencesViewModel.cs](dotnet/src/Pencil2.App/Absences/DailyAbsencesViewModel.cs#L1171) · [ImportCenterViewModel.cs](dotnet/src/Pencil2.App/ImportCenter/ImportCenterViewModel.cs#L844) · [ContinuousAssessmentMarksViewModel.cs](dotnet/src/Pencil2.App/Grades/ContinuousAssessmentMarksViewModel.cs#L327) · [GradesResultsViewModel.MassarComparison.cs](dotnet/src/Pencil2.App/Grades/GradesResultsViewModel.MassarComparison.cs#L233) · [AppLogging.cs](dotnet/src/Pencil2.App/Services/AppLogging.cs#L34)

---

## Important findings

- **I1. `[Simplicity][Quality]` God ViewModels and constructor parameter explosion** — [ImportCenterViewModel.cs:111-144](dotnet/src/Pencil2.App/ImportCenter/ImportCenterViewModel.cs#L111-L144) (5,880 LoC across 7 partials, 32 ctor params with 22 optional), plus 36 additional classes with ≥10 constructor parameters
  - Evidence: `ImportCenterViewModel` combines 7 partial files (including `.cs` 2,112 LoC, `.Fet.cs` 1,730 LoC, `.Batch.cs` 1,173 LoC) and takes 32 constructor parameters (22 optional `= null`). Other extreme constructors include `FetMappingCorrectionPlan` (24 params), `StudentsListViewModel` (19 params / 10 optional), `TeachersViewModel` (17 / 14 optional), `StudentProfileViewModel` (16 / 13 optional), `ShellViewModel` (16 / 8 optional), `TimetableRedistributionViewModel` (15 / 9 optional), and `DailyReportService` (15 / 8 optional).
  - Principle violated: SRP, AI Failure Modes #8 (Long functions/classes), #9 (Parameter explosion), and #14 (Optional dependency sprawl masking missing DI registrations).
  - Suggested fix: Decompose `ImportCenterViewModel` into focused per-import-source ViewModels (Massar students, PPR teachers, FET timetable, Grades batch, Absences batch, Transfers) hosted by a thin coordinator VM, each requiring non-nullable constructor dependencies. Bundle cohesive option/service groups into small parameter objects where ≥5 arguments remain.

- **I2. `[Simplicity][Quality]` Confirmed correction plans repeat audit equality**. Five plans repeated the same field comparison and the student-file plan compared the fields inline. The grade-teacher snapshot used a wider ID type than the other snapshots. Plans have distinct scope checks and timing. Extract the common audit snapshot/comparison first and keep domain-specific verification in each plan. Test that a changed audit payload fails final validation in multiple correction types. [Affiliation](dotnet/src/Pencil2.Infrastructure/Data/AffiliationCorrectionPlan.cs) · [Assignment](dotnet/src/Pencil2.Infrastructure/Data/AssignmentCorrectionPlan.cs) · [Grade teacher](dotnet/src/Pencil2.Infrastructure/Data/GradeTeacherCorrectionPlan.cs) · [Profile](dotnet/src/Pencil2.Infrastructure/Data/ProfileCorrectionPlan.cs) · [Student movement](dotnet/src/Pencil2.Infrastructure/Data/StudentMovementCorrectionPlan.cs) · [Student file](dotnet/src/Pencil2.Infrastructure/Data/StudentFileCorrectionPlan.cs)

- **I3. `[Speed]` Daily absence loading performs serial reads and per-row collection changes**. After date validation, `LoadRosterAsync` awaits the roster, schedule, session status, and absence-day reads in sequence and publishes students through separate collection notifications. The grid's row-count binding triggers tab-stop synchronization. The November probe already realized only 6 of 200 rows and isolated a then-synchronous holiday lookup on a cold connection. Compare batched publication and measured off-dispatcher reads, preserving cancellation, row subscriptions, selection, and focus. Parallel cold opens can increase latency. SQLite async methods execute synchronously at the provider, and an ambient EF context cannot serve concurrent operations. [Roster load](dotnet/src/Pencil2.App/Absences/DailyAbsencesViewModel.cs#L919) · [RovingGridBehavior.cs](dotnet/src/Pencil2.UI/Behaviors/RovingGridBehavior.cs#L215) · [November NavPerf baseline](docs/audits/pencil2-performance-baseline-2026-11-17.md#L94) · [Microsoft.Data.Sqlite async limitations](https://learn.microsoft.com/en-us/dotnet/standard/data/sqlite/async)

- **I4. `[Simplicity][Speed]` Arabic character folding is repeated**. Share the Form D, combining-mark removal, and letter mapping. `NormalizeKey` lowercases and strips punctuation and spaces. `FoldArabic` transliterates digits and retains case and punctuation. Preserve those caller contracts. Fixed, frequently used regex patterns are candidates for `[GeneratedRegex]` (available since .NET 7), with existing options, culture behavior, and replacement order. The cache holds 15 static patterns by default. Establish actual cache and allocation costs with an import benchmark. `NameResolver` constructs title patterns dynamically and needs a separate approach. [NormalizeKey and FoldArabic](dotnet/src/Pencil2.Application/ImportCenter/ImportNormalizer.cs#L46) · [BaseSubject](dotnet/src/Pencil2.Application/Grades/SubjectAveraging.cs#L20) · [NameResolver.cs](dotnet/src/Pencil2.Application/Aliases/NameResolver.cs#L120) · [Microsoft source generators](https://learn.microsoft.com/en-us/dotnet/standard/base-types/regular-expression-source-generators) · [Regex cache](https://learn.microsoft.com/en-us/dotnet/api/system.text.regularexpressions.regex.cachesize?view=net-10.0)

- **I5. `[Speed][Simplicity]` Redundant & unbounded full-year compensation queries in `DailyReportService`** — [DailyReportService.cs:424-464](dotnet/src/Pencil2.Application/Staff/DailyReportService.cs#L424-L464)
  - Evidence: Calls `_compensation.QueryAsync(..., Page: 1, PageSize: int.MaxValue)` for `(year, day, day)` at L424–427, repeats the **identical** query at L442–445 inside `CountAndListCompensationAsync`, and then loads the **entire year** via `_compensation.ListByYearAsync(year, ct)` at L448 only to filter `.Where(row => row.Compensated && (row.CompensatedDate == day || ...))` in memory.
  - Principle violated: Performance (duplicate query + unbounded annual table scan) & KISS.
  - Reuse the absence-date query's rows after persistence. Query completions on `CompensatedDate == day` with the existing fallback to `AbsenceDate == day` when the completion date is absent. Preserve completions for absences on earlier days and historical reports outside the normal query's retention filter. The repository currently applies paging after loading and filtering. [EfCompensationRepository.cs](dotnet/src/Pencil2.Infrastructure/Repositories/EfCompensationRepository.cs#L78)

- **I6. `[Speed]` Multi-collection EF `Include` Cartesian explosion without `AsSplitQuery()`** — [EfTeacherProfileDetailsRepository.cs:27-32,41-46](dotnet/src/Pencil2.Infrastructure/Repositories/EfTeacherProfileDetailsRepository.cs#L27-L32)
  - Evidence: Both `GetAsync` and `SaveAsync` chain `.Include(x => x.Qualifications).Include(x => x.ServiceHistory)` in a single SQL `LEFT JOIN` query.
  - Principle violated: Performance (EF Core Cartesian explosion across two child collections).
  - Compare query shape and timings with realistic child counts. If a split query wins, verify consistency on read and in the tracked save. [EF Core split-query trade-offs](https://learn.microsoft.com/en-us/ef/core/querying/single-split-queries)

- **I7. `[Simplicity]` Review interfaces by the dependency they isolate**. Implementation counts alone do not show maintenance cost. Evaluate live consumers, layer direction, external side effects, and test seams before consolidating. For example, CSV export and app restart isolate filesystem/dialog or process behavior. [CsvExportSink.cs](dotnet/src/Pencil2.App/Services/CsvExportSink.cs) · [AppRestart.cs](dotnet/src/Pencil2.App/Services/AppRestart.cs)

- **I8. `[Simplicity]` The Attadbir import contract is scaffold code**. A symbol search in C# source and tests found declarations and a test-corpus comment. The infrastructure README describes the intended migration contract. Confirm whether that import is planned before moving or removing the scaffold. The repository explicitly uses `.scratch/` for issues and specs, so the file count provides no basis for excluding it. The purpose and current use of the Rust workspace are outside this finding. [AttadbirImportService.cs](dotnet/src/Pencil2.Infrastructure/AttadbirImport/AttadbirImportService.cs#L78) · [Attadbir README](dotnet/src/Pencil2.Infrastructure/AttadbirImport/README.md) · [Issue tracker](docs/agents/issue-tracker.md)

- **I9. `[Simplicity]` Separate responsibilities where complex methods change together.** Examine `TimetableSaveService.SaveAsync` and `AcademicWriteGuard.EvaluateYear` at their existing validation and write boundaries. Preserve precedence when restructuring `BranchDetection`. The two cited grids contain a fixed set of analytics bands or cycle affiliations. Height constraints have a stronger case in large rosters with measured layout cost. [TimetableSaveService.cs](dotnet/src/Pencil2.Application/Timetable/TimetableSaveService.cs#L54) · [AcademicWriteGuard.cs](dotnet/src/Pencil2.Application/Auth/AcademicWriteGuard.cs#L275) · [BranchDetection.cs](dotnet/src/Pencil2.Application/StageRules/BranchDetection.cs#L11) · [Analytics bands](dotnet/src/Pencil2.App/Absences/AbsenceAnalyticsViewModel.cs#L72) · [Teacher affiliations](dotnet/src/Pencil2.App/Teachers/TeacherDetailViewModel.cs#L381)

- **I10. `[Quality]` Inline user-facing errors bypass French translations.** Timetable and student commands produce Arabic UI text directly even though the app has Arabic and French resource files. For bilingual surfaces, translate errors by key or code at the presentation boundary. Preserve Arabic data labels and import markers according to their contracts. [TimetableSaveService.cs](dotnet/src/Pencil2.Application/Timetable/TimetableSaveService.cs#L69) · [StudentCommands.cs](dotnet/src/Pencil2.Application/Students/StudentCommands.cs#L365) · [Resource conventions](dotnet/src/Pencil2.App/Resources/README.md)

- **I11. `[Quality]` Track coverage through behavior and entry points**. `Pencil2.App.Tests` already has WPF cases for `LookupPicker` and grid behavior. The footprint table shows the size of separately named test projects. It cannot establish what behavior is exercised. The specific grading gaps below give concrete cases to test. [LookupPickerTests.cs](dotnet/tests/Pencil2.App.Tests/Theming/LookupPickerTests.cs#L16) · [GridBehaviorTests.cs](dotnet/tests/Pencil2.App.Tests/Behaviors/GridBehaviorTests.cs)

---

## Grading formulas and Massar compatibility

The supported algorithm is `pencil2.stage-rules/current-v1`. The rule set supplies weights and coefficients for the data school year and cycle. Current calculation reads select a revision using the reference date. The 2025/2026 collegial reference payload is labeled preview data. [Algorithm contract](dotnet/src/Pencil2.Application/StageRules/Packages/RulePackageFormat.cs#L14) · [Rule selection](dotnet/src/Pencil2.Infrastructure/Data/StageRules/EfStageRuleSetStore.cs#L61) · [Class results preview](dotnet/src/Pencil2.Application/Grades/ClassResultsCalculationService.cs#L79)

| Calculation | Behavior in the current tree |
|---|---|
| Subject | With both groups of marks, `mean(exams) × exam weight + mean(activities) × activity weight`. With one group, use its mean. Paired groups require a resolved weight rule. A winning justified absence can replace an older mark for the same assessment. [SubjectAveraging.cs](dotnet/src/Pencil2.Application/Grades/SubjectAveraging.cs#L116) · [StudentAverages.cs](dotnet/src/Pencil2.Application/Grades/StudentAverages.cs#L169) |
| Term and year | Term average is `Σ(subject average × coefficient) / Σ(coefficient)`, rounded to two places. The annual general average combines the already rounded terms and rounds the result. A lone term can be displayed provisionally. The official annual ranking requires both terms. Annual per-subject averages combine terms before rounding. [StudentAverages.cs](dotnet/src/Pencil2.Application/Grades/StudentAverages.cs#L49) · [ClassResultsCalculationService.cs](dotnet/src/Pencil2.Application/Grades/ClassResultsCalculationService.cs#L465) |
| Ranking | For eligible students, compare rounded results within each section or education level. Ties share the same competition rank, such as `1, 1, 3`. [ClassResultsCalculationService.cs](dotnet/src/Pencil2.Application/Grades/ClassResultsCalculationService.cs#L726) |
| Massar comparison | Keep the workbook's published average separate from the reconstruction. The reconstruction applies the same coefficient engine to published subject averages, which may already be rounded, and compares local and published values at two places. [MassarAverageComparisonService.cs](dotnet/src/Pencil2.Application/Grades/MassarAverageComparisonService.cs#L330) · [Reconstruction](dotnet/src/Pencil2.Application/Grades/MassarAverageComparisonService.cs#L598) · [Comparison](dotnet/src/Pencil2.Application/Grades/MassarAverageComparisonService.cs#L697) |

- **G1. High · the student card and profile omit the education level when resolving coefficients.** Both paths know the section but omit both `Section` and `LevelCode` from `GradingContextInput`. Collegial rules in the reference table are keyed by level. For a synthetic `1APIC` student with maths 16 at coefficient 5 and social studies 12 at coefficient 3, the results context can compute `(16 × 5 + 12 × 3) / 8 = 14.50`. Card/profile context cannot match those rules without a wildcard-level override. Reuse the same level context from the year- and cycle-scoped section or roster. Extend the existing agreement test beyond its wildcard-level fixture. [Card](dotnet/src/Pencil2.Application/Students/StudentCardQuery.cs#L110) · [Profile](dotnet/src/Pencil2.Application/Profile/StudentProfileQuery.cs#L188) · [Results](dotnet/src/Pencil2.Application/Grades/ClassResultsCalculationService.cs#L224) · [Context builder](dotnet/src/Pencil2.Application/StageRules/GradingContext.cs#L45) · [Coefficients](dotnet/src/Pencil2.Infrastructure/reference-data/coefficients.csv#L2) · [Agreement test](dotnet/tests/Pencil2.Application.Tests/Grades/GradingPolicyAgreementTests.cs#L296)
- **G2. Medium · exam-count lookups bypass revision applicability.** Periodic grade sheets and exam paper tracking read `GetActiveAsync`, which takes the active revision by school year. `GetForCalculationAsync` applies an effective-date window and can select a closed revision. Decide the reference date for suggestions and new receipts, then verify overlapping historical revisions and preserve expected counts already recorded on receipts. [Periodic sheet](dotnet/src/Pencil2.Application/Grades/PeriodicGradeSheetService.cs#L261) · [Exam receipts](dotnet/src/Pencil2.Application/Grades/ExamPaperTrackingService.cs#L521) · [Active and date-scoped reads](dotnet/src/Pencil2.Infrastructure/Data/StageRules/EfStageRuleSetStore.cs#L31)
- **G3. Medium · a formula cell can look like an empty mark.** Tinsel reproduced this with a synthetic uncached formula in ClosedXML 0.105.1. The cell reported a formula with a blank loaded value. NotesCc and Massar-average readers have no explicit formula-state check before treating the cell as empty. Define whether each import accepts a published cached value or requires a diagnostic for missing cache, errors, or formulas it cannot evaluate. Verify literal zero, blank cells, numeric formula caches, missing caches, and formula errors in synthetic workbooks. [NotesCc](dotnet/src/Pencil2.Infrastructure/ImportCenter/Readers/NotesCcLayout.cs#L281) · [Massar averages](dotnet/src/Pencil2.Infrastructure/ImportCenter/Readers/MassarAverageWorkbookReader.cs#L367) · [Pinned dependencies](dotnet/Directory.Packages.props#L22) · [ClosedXML formula values](https://docs.closedxml.io/en/latest/concepts/formula-calculation.html)
- **G4. Medium · numerical parity around rounding boundaries needs a reference.** The binary `Round2` implementation preserves Electron behavior. In a synthetic weighted term with marks 10.00 and 10.02 at weights 3 and 1, the binary computation can produce a displayed 10.00 where rounding the exact decimal 10.005 half-up yields 10.01. General averages, per-subject annual averages, and workbook reconstructions round at different points. Add boundary and rank fixtures for these stages before any change to the numeric representation. Establish Massar's behavior with an authorized reference before treating a one-hundredth difference as a defect in either system. [Round2](dotnet/src/Pencil2.Domain/Grading/GradeValues.cs#L46) · [Golden rounding examples](dotnet/fixtures/golden/student-averages.json#L396) · [Annual combination](dotnet/src/Pencil2.Application/Grades/StudentAverages.cs#L125)
- **G5. Low · share semester parsing across grade consumers.** The two `TrySemester` implementations repeated invariant parsing and accepted only numeric 1 and 2. Reuse one grammar for grade partitioning and issuance inputs. Preserve legacy numeric text, whitespace, and invalid-value behavior. Separate preview and official rule-selection gates serve different purposes. [StudentAverages.cs](dotnet/src/Pencil2.Application/Grades/StudentAverages.cs) · [ClassResultsCalculationService.cs](dotnet/src/Pencil2.Application/Grades/ClassResultsCalculationService.cs)

The national reference table contains 2025/2026 collegial bulletin provenance. The Ministry's 090-26 memo concerns preparing 2026/2027 national baccalaureate exam proposals and refers to earlier assessment guidance. The documents reviewed do not establish a replacement set of coefficients, rounding rules, or rank rules for the calculations above. A verified change needs its own source, applicability scope, and regression fixtures. A formula change also requires a new algorithm identity. [Reference coefficients](dotnet/src/Pencil2.Infrastructure/reference-data/coefficients.csv#L1) · [Ministry memo 090-26](https://pw.men.gov.ma/sites/default/files/2026-10/%D9%85%D8%B0%D9%83%D8%B1%D8%A9%20%D8%B1%D9%82%D9%85%20090-26.pdf#page=1) · [Package reader validation](dotnet/src/Pencil2.Application/StageRules/Packages/RulePackageReader.cs#L138)

## Older APIs and current .NET alternatives

- **A1. Framework obsolescence.** The targeted source scan looked for `[Obsolete]`, `SYSLIB` suppressions, and common retired APIs. The reviewed paths yielded no confirmed .NET 10 obsoletion. `Regex.Replace`, `Math.Round`, and `GetAwaiter().GetResult()` remain supported. The issues in this report concern the call pattern or its semantics. The repository already uses static `Rfc2898DeriveBytes.Pbkdf2`, the documented alternative to the constructors deprecated in .NET 10. [DatabaseKeyManager.cs](dotnet/src/Pencil2.Infrastructure/Encryption/DatabaseKeyManager.cs#L1111) · [Microsoft .NET 10 obsoletions](https://learn.microsoft.com/en-us/dotnet/core/compatibility/core-libraries/10.0/obsolete-apis)
- **A2. Local compatibility code.** The provisional `SubjectAveraging.ComputeSubjectAverage` is called by tests in this tree. Production official averages use `ComputeOfficialSubjectAverage`. The legacy weights remain available as a labeled display fallback. `NormalizeSubjectName` delegates to `BaseSubject` and has live callers. Preserve historical assessment suffix recognition for existing records and pin the provisional calculation's parity contract before restricting its visibility. `GetActiveAsync` is an active-revision lookup with live consumers and needs the call-site review in G2. [SubjectAveraging.cs](dotnet/src/Pencil2.Application/Grades/SubjectAveraging.cs#L49) · [Official caller](dotnet/src/Pencil2.Application/Grades/StudentAverages.cs#L313) · [Golden parity test](dotnet/tests/Pencil2.Application.Tests/Golden/cc-rulesParityTests.cs#L109)
- **A3. Small modernization candidates.** `double.IsFinite` and `float.IsFinite` express the current NaN/infinity checks directly. Massar comparison already uses `double.IsFinite`. Keep numeric-string parsing and range validation distinct. Risk scores and BM scores use the same away-from-zero helper. Official grades use the Electron half-up helper, which differs on negative midpoints. Consolidate within a domain only after checking ranges and tests. [GradeValues.cs](dotnet/src/Pencil2.Domain/Grading/GradeValues.cs#L23) · [Massar comparison](dotnet/src/Pencil2.Application/Grades/MassarAverageComparisonService.cs#L697) · [StudentRiskEngine.cs](dotnet/src/Pencil2.Application/Profile/StudentRiskEngine.cs#L17) · [BmScoringEngine.cs](dotnet/src/Pencil2.Application/Profile/BmScoringEngine.cs#L354) · [RoundingHelpersAgreeTests.cs](dotnet/tests/Pencil2.Application.Tests/Grades/RoundingHelpersAgreeTests.cs)

---

## Nits

- **N1. `[Quality]` Task/Phase scaffolding comments in production code (93 occurrences)** — [App.xaml.cs:174,196](dotnet/src/Pencil2.App/App.xaml.cs#L174), [ImportCenterViewModel.cs:1849](dotnet/src/Pencil2.App/ImportCenter/ImportCenterViewModel.cs#L1849), [TimetableViewModel.cs:315](dotnet/src/Pencil2.App/Timetable/TimetableViewModel.cs#L315), [UnresolvedWorklistViewModel.cs:1](dotnet/src/Pencil2.App/UnresolvedWorklist/UnresolvedWorklistViewModel.cs#L1), [ImportPipeline.cs:1047](dotnet/src/Pencil2.Application/ImportCenter/ImportPipeline.cs#L1047)
  - Evidence: Comments such as `// Task 21 / D-RF9:`, `// Phase C.2:`, `// Step 2b:`, and `// Task 9 / D-RF8:` leak implementation-plan numbering into source files (Section B / AI Failure Mode #4).
  - Suggested fix: Strip step/task numbers and retain only comments explaining *why* an invariant exists.

- **N2. `[Quality]` 33 `= null!` null-forgiving field initializers** — e.g. [ImportCenterViewModel.Batch.cs:22-26](dotnet/src/Pencil2.App/ImportCenter/ImportCenterViewModel.Batch.cs#L22-L26)
  - Evidence: `_loadFilesCommand = null!;` etc. rely on partial-class initialization ordering instead of constructor assignment or nullable declarations.
  - Suggested fix: Initialize commands in the constructor or declare nullable with explicit guards.

- **N3. `[Quality][Simplicity]` Generic `*Helper` / `*Manager` names (5 classes) & duplicated FlowDocument table helpers** — [DatabaseKeyManager.cs:50](dotnet/src/Pencil2.Infrastructure/Encryption/DatabaseKeyManager.cs#L50), [ThemeManager.cs:20](dotnet/src/Pencil2.UI/Theming/ThemeManager.cs#L20), [FlowDocumentPrintHelper.cs:9](dotnet/src/Pencil2.App/Common/Documents/FlowDocumentPrintHelper.cs#L9), [StaffFlowDocumentHelper.cs:8](dotnet/src/Pencil2.App/Staff/StaffFlowDocumentHelper.cs#L8), [TimetableExitDialogHelper.cs:12](dotnet/src/Pencil2.App/Timetable/TimetableExitDialogHelper.cs#L12); `HeaderCell` duplicated in [ExamPaperTrackingPrintService.cs:160](dotnet/src/Pencil2.App/Grades/Documents/ExamPaperTrackingPrintService.cs#L160), [PeriodicGradeSheetPrintService.cs:207](dotnet/src/Pencil2.App/Grades/Documents/PeriodicGradeSheetPrintService.cs#L207), [CompensationPrintService.cs:181](dotnet/src/Pencil2.App/Staff/CompensationPrintService.cs#L181)
  - Evidence: Generic `*Helper`/`*Manager` names (Section A / AI Failure Mode #7) and identical FlowDocument `HeaderCell` / `table.RowGroups.Add(body)` styling blocks repeated across print services.
  - Suggested fix: Consolidate shared `FlowDocument` table/cell builders into `FlowDocumentPrintBuilder` and rename generic types to specific domain roles.

- **N4. `[Quality]` Repeated timetable geometry encodes day and slot counts.** Three grid projections use the same fixed day count and slot-bound calculation. Read shared day/slot definitions and preserve span/layout parity across the projections. The teacher editor's shadow needs a rendering measurement to support a performance change. [TimetableGridModel.cs](dotnet/src/Pencil2.App/Timetable/TimetableGridModel.cs#L73) · [TeacherEditorView.xaml](dotnet/src/Pencil2.App/Teachers/Views/TeacherEditorView.xaml#L14)

- **N5. `[Quality]` Two dialogs detach view-model events when data context changes.** Both load commands already use the guarded command path. The dialogs lack explicit detachment on close. Verify the lifetime of reused view models before adding close-time cleanup. [Student card dialog](dotnet/src/Pencil2.App/Students/Views/StudentCardDialog.xaml.cs#L15) · [Issuance history dialog](dotnet/src/Pencil2.App/StudentProfile/Views/StudentProfileIssuanceHistoryDialog.xaml.cs#L15) · [Card load command](dotnet/src/Pencil2.App/Students/StudentCardViewModel.cs#L30) · [Issuance history load command](dotnet/src/Pencil2.App/StudentProfile/StudentProfileIssuanceHistoryViewModel.cs#L87)

---

## Prioritized Action Plan

| Order | IDs | Change and verification |
|---|---|---|
| 1 | G1 | Supply the same education-level context to card, profile, and results. Verify a level-specific coefficient set end to end. |
| 2 | C2, I5 | Batch guard reads with the write and consolidate compensation day reads. Use a query counter, rollback tests, and an absence recorded on a different day from its compensation. |
| 3 | G2–G4 | Confirm revision-date and workbook rules before changing historical behavior. Cover reference dates, archived receipts, formula caches, exact midpoints, annual rounding and ties. |
| 4 | C1, C4, C5 | Await timetable confirmation, expose unexpected stale failures in diagnostics, and tighten absence repository contracts. Measure the transaction path before changing its final-validation contract. |
| 5 | I2, I4, G5, A3 | Share the confirmed audit comparison, Arabic folding, and semester parser. Preserve domain-specific policies and validate parity on existing corpora. |
| 6 | C3, I3, I6 | Remeasure connection setup, absence loading and profile queries. Verify lifecycle, transaction, and UI behavior for each performance change. |
| 7 | I1, I7–I10 | Reduce coupling around active change points. Confirm Attadbir ownership, UI localization requirements, and the controls affected by layout changes. |

---

## What's good

1. Sampled EF read paths use `AsNoTracking()` and lease contexts through the ambient scope. Tracked paths that update loaded entities depend on EF change tracking. [Class council reads](dotnet/src/Pencil2.Infrastructure/Repositories/EfClassCouncilRepository.cs#L21) · [Teacher profile read and save](dotnet/src/Pencil2.Infrastructure/Repositories/EfTeacherProfileDetailsRepository.cs#L23)
2. **Strong security and persistence invariants:** `SqliteConnectionFactory` uses `SQLitePCL.raw.sqlite3_key` over raw byte spans, zeros buffers via `CryptographicOperations.ZeroMemory`, fails closed via `AssertCipherProvider()`, and gates exclusive backup/restore/rekey operations cleanly via `DatabaseLifecycle`.
3. Existing tests distinguish official calculation when weights are present from a blocked result when weights are missing. Golden fixtures also capture rounding behavior. [OfficialSubjectAverageTests.cs](dotnet/tests/Pencil2.Application.Tests/StageRules/OfficialSubjectAverageTests.cs) · [Golden parity tests](dotnet/tests/Pencil2.Application.Tests/Golden/student-averagesParityTests.cs)
4. **Targeted performance improvements already landed:** Earlier bottlenecks were demonstrably fixed—`StudentFilesView.xaml` virtualization cut median repeat visit time by 98.3% (24.46 s → 0.42 s), and `TimetableValidator` now buckets pairwise checks by `(Day, Period)` and memoizes baseline validations with a `ConditionalWeakTable` + FNV fingerprint.
5. Generation checks in the daily absence loader prevent an earlier query from replacing a newly selected roster. [DailyAbsencesViewModel.cs](dotnet/src/Pencil2.App/Absences/DailyAbsencesViewModel.cs#L919)

---

## Verification

- Application test selection covering Grades and StageRules. **284 passed.**
- Infrastructure test selection covering StageRules, Massar average workbook reads, and scoped class-results grade reads. **169 passed.**
- Additional application selection including Electron grading parity fixtures and daily reports. **49 passed.**
- App selection covering lookup and grid behavior, timetable teacher interactions, and daily absence view models. **60 passed.**
- Grok 4.7 reviewed production duplication. Tinsel Alpha reviewed grade calculation and Excel formula handling, including a synthetic probe of the pinned ClosedXML version. Gemini 4 Neon verified the .NET API classification, the scope of the performance findings, and the existing UI tests. Cursor declined the Neon run under its weekly usage limit. The replacement run used Antigravity, which reported `gemini-4-neon-high`.
- The test selections exercise existing behavior. The proposed level-context, reference-date, and formula-cache regression cases are follow-up work. The current UI and database performance figures were not remeasured in this review.

## Execution measurements

The initial Release NavPerf run used an isolated encrypted database with 200 synthetic students and three staged visits to Daily Absence. End-to-end shell navigation was disabled for this run.

| Measurement | Observed |
|---|---:|
| EF context creation without a connection, mean | 0.1 ms |
| Pooled EF connection open, mean | 0.4 ms |
| Physical encrypted EF connection open, mean | 647.7 ms |
| Staged Daily Absence visits | 1,130.9 ms, 874.2 ms, 37.2 ms |
| Daily Absence activation after warm-up in the attribution probe | 1.2–2.0 ms |

The staged visits included two logical connection opens each. The measurements justify investigating intermittent physical connection setup and dispatcher blocking before restructuring roster reads or changing the connection interceptor. Attribution used a separate sequence, and its warmed activation is a distinct measurement from the staged visits.

Neon repeated the isolated 200-student, three-visit benchmark immediately before and after moving the section and roster reads off the dispatcher. The first staged visit's activation stall fell from **757.4 ms to 125.5 ms**, and the second visit's maximum UI stall fell from **682.0 ms to 10.0 ms**. First-visit total wall time rose from **1,057.2 ms to 1,789.4 ms** in that pair of runs. These are synthetic staged visits. The change reduces dispatcher blocking while physical connection setup still contributes to cold elapsed time. Per-open SQLCipher validation stays in place.

The teacher-profile probe alternated the two EF query shapes against the existing model on an in-memory SQLite database. At two qualifications and two history records, the median was 0.573 ms for the single query and 0.579 ms for the split query. At 16 of each, it was 2.714 ms and 0.828 ms respectively. Each mode ran 200 measured reads per case after warm-up. These synthetic cardinalities do not establish a production distribution. Keep the consistent single-query read and save until real usage justifies changing the read plan.

## Implementation verification

| Finding | Implementation and verification |
|---|---|
| G1 | Card, profile and results now share education-level resolution, prioritizing the section mapping from the data school year and cycle. Profile reuses that map for age evaluation. Tests cover a missing wildcard, a stale stored level, and a historical class mapping. Neon passed **344 targeted application tests**. The parent review tightened the regression case for differently cased section codes. [Grading context](dotnet/src/Pencil2.Application/StageRules/GradingContext.cs#L82) · [Agreement tests](dotnet/tests/Pencil2.Application.Tests/Grades/GradingPolicyAgreementTests.cs#L225) |
| C2 | The bulk status write and its cycle-scoped year check share a unit of work. The EF repository reads the relevant IDs in one batch for the normal 500-item limit. The default port implementation preserves compatibility for adapters that only implement single-record reads. [StudentCommands.cs](dotnet/src/Pencil2.Application/Students/StudentCommands.cs#L363) · [Bulk status integration tests](dotnet/tests/Pencil2.Infrastructure.Tests/Data/StudentStatusBulkUnitTests.cs) |
| I5 | Daily reports reuse the absence-date rows and query completions by completion date, including the legacy null-date case. The completion result is authoritative when empty. It can differ from the occurrence counts, which retain the existing absence-date and completion-retention filters. [DailyReportService.cs](dotnet/src/Pencil2.Application/Staff/DailyReportService.cs#L440) · [Completion query integration tests](dotnet/tests/Pencil2.Infrastructure.Tests/Repositories/CompensationCompletionQueryTests.cs) |
| G2 | The four exam-count reads still use the active revision. The request has no exam date, and the periodic suggestion has no semester or date argument. Selecting an effective revision for historical display, new receipts and corrections needs a reference-date decision for each operation. |
| G3 | NotesCc marks with an empty formula result or an unreadable formula now follow the cell rejection path. Massar average comparisons show the worksheet cell location. Literal blanks and usable numeric values retain their reader behavior. **47 Release reader tests passed.** [NotesCc](dotnet/src/Pencil2.Infrastructure/ImportCenter/Readers/NotesCcLayout.cs#L282) · [Massar averages](dotnet/src/Pencil2.Infrastructure/ImportCenter/Readers/MassarAverageWorkbookReader.cs#L368) |
| G4 | Added regression cases for weighted and annual binary midpoints. The current algorithm identity and rounding arithmetic remain in use. **53 Release tests passed** across rounding, grading, and NotesCc validation. [Boundary tests](dotnet/tests/Pencil2.Application.Tests/Grades/RoundingBoundaryContractTests.cs) |
| G5, A3 | Results and averages share invariant semester parsing. Grade entry uses `double.IsFinite` and `float.IsFinite` for its existing numeric checks. The tests cover legacy numeric semester text, term-1 issuance inputs, and the distinction between numeric zero and non-finite input. [StudentGradeIdentity.cs](dotnet/src/Pencil2.Application/Grades/StudentGradeIdentity.cs#L70) · [GradeValues.cs](dotnet/src/Pencil2.Domain/Grading/GradeValues.cs#L22) |
| C1 | The timetable editor awaits confirmation. Saving, closing or repeating the command while confirmation is pending cannot apply a second operation or delete after the editor closes. The infrastructure correction validations keep the existing transaction contract. [TimetableTeacherEditViewModel.cs](dotnet/src/Pencil2.App/Timetable/TimetableTeacherEditViewModel.cs#L483) |
| C5 | A superseded daily absence save emits a warning with the error type and generation numbers. Cancellation and expected validation stay out of this event. The warning omits the exception object and student data. The current roster is unaffected. [DailyAbsencesViewModel.cs](dotnet/src/Pencil2.App/Absences/DailyAbsencesViewModel.cs#L1176) |
| C4 | Deletion resolves the absence record, checks its cycle and data school year, and writes inside one transaction. A missing scoped row results in zero writes. An adapter that lacks this lookup fails explicitly. The remaining repository defaults serve existing test and compatibility paths. [AbsenceService.cs](dotnet/src/Pencil2.Application/Absences/AbsenceService.cs#L221) · [IAbsenceRepository.cs](dotnet/src/Pencil2.Application/Absences/IAbsenceRepository.cs#L65) |
| I3 | Holiday validation, section lookup and roster reads run sequentially off the dispatcher. The view model publishes only while the load generation remains current. Existing collection and focus behavior stays in place. The staged performance measurements above report cold and warm effects separately. [DailyAbsencesViewModel.cs](dotnet/src/Pencil2.App/Absences/DailyAbsencesViewModel.cs#L756) · [Dispatcher regression](dotnet/tests/Pencil2.App.Tests/Absences/DailyAbsencesViewModelDateValidationTests.cs#L195) |
| I2 | Six confirmed-correction plans now share the persisted audit snapshot and its equality check. Each plan retains its original scope, ordering and timing checks. The affiliation and assignment regression cases verify that a changed audit payload before final commit rolls back the correction. [SavedAuditSnapshot.cs](dotnet/src/Pencil2.Infrastructure/Data/SavedAuditSnapshot.cs) |
| I4 | Shared Arabic letter folding, with source-generated fixed regexes. The two callers preserve their original digit, punctuation, and casing policies. **99 Release normalizer and corpus tests passed.** [ImportNormalizer.cs](dotnet/src/Pencil2.Application/ImportCenter/ImportNormalizer.cs) |
| I1, I10 | ImportCenter history now has one reader for the attempt ledger, audit rows and undo eligibility. History revision checks and publishing stay in the view model. Historical-year banners, actions and confirmations use Arabic and French resources, and expiry dates retain Gregorian year/month/day formatting. The independent Release localization and historical-year selection passed **7 tests**. [History loader](dotnet/src/Pencil2.App/ImportCenter/RecentImportHistoryLoader.cs) · [Historical-year presentation](dotnet/src/Pencil2.App/ImportCenter/ImportCenterViewModel.SchoolYear.cs) |
| I7–I9 | CSV export and app restart remain active external-effect and testing boundaries. The Attadbir scaffold has no runtime consumer and remains a decision for the migration owner. The sampled analytics band and affiliation grids are small by construction. Wider ImportCenter decomposition, layout work and precedence-sensitive policy simplification need their own scope. |

The final Release solution build succeeded with **zero warnings and errors**. The post-build runs passed **281 Domain tests**, **2,528 Application tests**, **53 targeted Infrastructure tests**, and **176 targeted App tests**. Earlier Release runs passed **187 infrastructure integration tests** and **126 ImportCenter, localization, and architecture tests**. The selections overlap.

## Remaining decisions

- **G2 and G4.** Identify the reference date for historical exam-count reads and new or corrected receipts. Obtain a Massar source for official rounding and ranking rules before introducing an algorithm revision. The current `pencil2.stage-rules/current-v1` outcomes remain covered by fixtures.
- **C1, C3 and I6.** The current evidence supports the timetable command fix and moving cold SQLite reads off the dispatcher. Treat changing correction commit validation, encrypted connection setup, or teacher-profile query shape as separate measured changes with transaction and lifecycle tests.
- **I1, I7–I10.** Confirm Attadbir's migration scope and the broader language and interface scope before pursuing further changes. The audit identified existing seams and small fixed-size grids where implementation counts or layout alone did not justify a rewrite.
