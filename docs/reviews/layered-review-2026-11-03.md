# Layered improvement review — 2026-11-03

- **Branch / tree:** working tree, including uncommitted timetable-rebuild changes
- **Scope:** the whole `dotnet/` solution — `Pencil2.Domain`, `Pencil2.Application`,
  `Pencil2.Infrastructure`, `Pencil2.UI`, `Pencil2.App`, the four test projects, CI,
  and repo/docs conventions
- **Method:** ten review lanes. Two completed as subagent runs (Domain, Application);
  the other eight hit the provider's free-usage limit and were completed inline.
  No source files were changed.
- **Excluded:** rules already enforced by tooling (`Nullable`,
  `TreatWarningsAsErrors`, .NET analyzers `Recommended`, `EnforceCodeStyleInBuild` —
  see `dotnet/Directory.Build.props`).

## Current state: the working tree does not compile

This is the first thing to fix; everything else is unverified until it is green.

```text
dotnet build Pencil2.sln -c Release
→ 3 errors in Pencil2.App:
  TimetableViewModel.cs(14,13): CS0101 TimetableViewKind already defined
  TimetableViewModel.cs(90,18): CS0101 ITimetableQuery already defined
  TimetableViewModel.cs(92,37): CS0111 GetLessonsAsync already defined
```

The new `dotnet/src/Pencil2.App/Timetable/ITimetableQuery.cs` duplicates declarations
still present in `TimetableViewModel.cs` (lines 14–19 and 89–94). Delete the old
block, then finish the wiring:

- `JsonTimetableQuery` exists but is **not registered**.
- `AppComposition.cs:228` still does `AddUnavailable<ITimetableQuery>()`.
- `PageRegistrations.cs:64` lists `ITimetableQuery` as a required port, so the page
  stays gated until the real implementation is registered.

The test suite was **not executed** after the build failure. Test-method counts below
are static counts, not execution results.

## Severity

- **P0** — blocks build/release or can corrupt data.
- **P1** — correctness, security, or data-loss risk.
- **P2** — architectural/maintainability risk that will slow future work.
- **P3** — polish, hygiene, or documentation.

---

## Scorecard

| Layer | Grade | Headline |
|---|---|---|
| Domain | **B** | Good business rules; weak invariants, ambiguous rounding contract |
| Application | **B+** | Excellent import/transaction discipline; fail-open defaults |
| Infrastructure | **B** | Strong security/persistence; XLSX limits and per-call options churn |
| App / WPF | **B−** | Good MVVM guardrails; oversized VMs; current build red |
| UI design system | **A−** | Token system is a real asset; localization/accessibility gaps |
| Tests | **B** | Broad but inverted pyramid; Domain is thin; no coverage gate |
| Build / CI | **B−** | Strict local build; CI is only build + test |
| Docs / process | **C+** | Lots of docs, but stale and no glossary/ADR index |

Grades are relative to a mature solo-developer desktop app, not absolute.

---

## Top 10 improvements

| # | Priority | Change | Why it matters | Effort |
|---|---|---|---|---|
| 1 | **P0** | Finish the timetable rebuild and restore a green build | Nothing else can be verified until this is fixed | 0.5 day |
| 2 | **P1** | Make `IAcademicWriteGuard` and `IUnitOfWork` required dependencies | Removes 19 fail-open paths that silently skip closed-year checks or transactions | 1–2 days |
| 3 | **P1** | Remove the silent default members from `IGradeStore` | A new adapter can silently lose undo data or treat every import cell as new | 1 day |
| 4 | **P1** | One rounding helper + boundary tests | Three implementations exist; binary midpoints such as `1.005` and `8.575` round down | 0.5 day |
| 5 | **P1** | Add size/row/column limits to `XlsxReader` and fuzz the import readers | A crafted `.xlsx` can exhaust memory/CPU | 1 day |
| 6 | **P1** | Raise Domain test coverage with property-based tests | Domain holds the highest-risk rules but has only 31 test methods | ongoing |
| 7 | **P2** | Unify the error model | Five-plus patterns make UI messages and logging inconsistent | 2–3 days |
| 8 | **P2** | Split the largest view-models and services | 1,468-line VMs and 1,091-line services are hard to test and review | ongoing |
| 9 | **P2** | Migrate hardcoded Arabic strings to resources | ~2,100 literals in App and ~960 in Application bypass the 443-key resx system | ongoing |
| 10 | **P2** | Harden CI: coverage, migration check, publish, vulnerability scan | The current workflow catches compile/test failures only | 1 day |

---

## 1. Domain

### What is strong

- `GradeValues.IsGradeEntered` correctly distinguishes a genuine `0` from “no mark”,
  which is a subtle and important rule.
- `GradeBands.Classify` rounds before comparing, and `IsInRange` enforces the 0–20 scale.
- `AuditableEntity` plus `ISoftDeletable` / `IAudited` / `ICycleScoped` give the
  persistence layer clear policy markers.
- Error codes such as `YEAR_CLOSED`, `TERM_CLOSED`, and `NOT_ASSIGNED` are a good contract.

### What to improve

1. **Rounding contract (P1).** `GradeValues.Round2` is
   `Math.Floor(value * 100 + 0.5) / 100` (`Grading/GradeValues.cs:47`), documented as
   “JS Math.round parity: half-up (towards +∞)”. Two other helpers use
   `Math.Round(..., MidpointRounding.AwayFromZero)`:
   - `Application/Profile/StudentRiskEngine.cs:17`
   - `Application/Profile/BmScoringEngine.cs:354`

   `RoundingHelpersAgreeTests` only checks `0.000–20.000`, and
   `ValueNormalizationTests` pins `0.005 → 0.01` and `-1.5 → -1.5`. That is not enough.
   Binary midpoints are inconsistent: `1.005 → 1.00`, `8.575 → 8.57`, while a decimal
   half-up rule would give `1.01` and `8.58`. Negative halves also diverge
   (`-0.125 → -0.12` vs `-0.13`).

   **Fix:** create one `GradeMath.Round2` in Domain. Decide explicitly whether the
   contract is “legacy JS parity” or “decimal half-up”. If correctness wins, carry
   grades/averages as `decimal` (or parse from invariant strings) rather than `double`;
   an epsilon hack will only move the boundary. Add tests for `1.005`, `2.675`,
   `8.575`, `9.995`, negatives, and band boundaries (`9.994 / 9.995 / 9.999 / 10.0`).
   If parity wins, document it and delete the two duplicate helpers.

2. **Two rule-set models (P2).** `Domain/Grading/StageRuleEntities.cs` defines
   `StageRuleSet`, `CoefficientRuleRow`, `ExamCountRuleRow`, and `SubjectWeightRuleRow`
   as payload DTOs. `Domain/Lookups/LookupRules.cs` defines `RuleSet`,
   `CoefficientRule`, `ExamCountRule`, and `SubjectWeightRule` as EF entities mapped to
   the same tables. They have the same shapes but different audit behavior, and the
   mapping lives in `EfStageRuleSetStore`. This will drift.

   **Fix:** move the payload DTOs to Application (or make them Application records),
   keep the EF entities in one place, and add a mapping test. Also remove
   `[NotMapped]` from `StageRuleEntities.cs:134`; EF annotations do not belong in Domain.

3. **Anemic entities (P2).** Most entities have public setters and invariants enforced in
   services. Start with the highest-risk aggregate: `GradeRecord`. Introduce value
   objects for `Grade` (0–20, entered/null), `SchoolYear`, `CycleCode`, and
   `SectionCode`; use private setters and factory methods. This makes invalid states
   unrepresentable and shrinks the services.

4. **Stringly-typed statuses (P2).** `RuleSetStatuses.Active/Closed` coexists with the
   literal `"active"` in `LookupRules.RuleSet.Status`. Use an enum plus an EF value
   converter, or at minimum one constants class used everywhere.

5. **Time representation (P2).** `DateTime`, `DateOnly`, and month strings
   (`AbsenceMonth`) coexist. Standardize: `DateOnly` for calendar dates, UTC `DateTime`
   for instants, `TimeProvider` for “now”. Add tests around school-year boundaries and
   DST-free assumptions.

6. **UI/localization leakage (P2).** `GradeValues.GradeHex` returns hex colors, and
   `RiskLevelLabels.Ar` is a public mutable array (`Profile/Risk.cs:17`). Domain also
   contains 226 lines with Arabic text. Return `GradeBand` / `RiskLevel` from Domain and
   map to colors/labels in UI; move labels to resx and make the array
   `IReadOnlyList<string>` or `ImmutableArray<string>`.

7. **Key types (P3).** Absence/identity entities use `long` IDs; most others use `int`.
   This may be a legacy rowid decision, but document it and keep cross-layer IDs
   consistent.

---

## 2. Application

### What is strong

- Import staging and idempotency are exemplary: SHA-256 re-check, one-commit tokens,
  per-row rejects, prepared commands.
- Transaction discipline is good where it is used: `IUnitOfWork` + `AmbientDbScope` +
  `EfUnitOfWork`.
- Authorization is centralized through `AccessPolicy` and `AcademicWriteGuard`.
- `TimeProvider` is used instead of `DateTime.Now`; review UX and architecture tests are
  strong.

### What to improve

1. **Fail-open guard defaults (P1).** There are 15 sites of the form:

   ```csharp
   _guard = guard ?? new AcademicWriteGuard(actor, () => new Permissive...Snapshot());
   ```

   Examples: `AbsenceService.cs:68`, `CorrespondenceService.cs:38`, `GradeStore.cs:164`,
   `GradeImportUndoService.cs:64`, `ImportPipeline.cs:270`,
   `FetSubjectMappingService.cs:78`, `FetTeacherMappingService.cs:132`,
   `OrientationService.cs:251/383`, `ProfileService.cs:177`, `CompensationService.cs:61`,
   `StaffAttendanceService.cs:68`, `StudentCommands.cs:41`, `StaffService.cs:42`,
   `TeacherService.cs:97`.

   Production DI does register a real guard, so this is not a live production bug today.
   But the default silently disables closed-year enforcement for any new composition,
   test, or tool that forgets the registration. That is the wrong default for an
   academic-integrity rule.

   **Fix:** make `IAcademicWriteGuard` a required constructor dependency. Move the four
   `Permissive*Snapshot` types to the test project, or make them `internal` and
   test-only. Add an architecture test that no `Permissive*` type is referenced from
   `src/`.

2. **Optional unit of work (P1).** `LoginService`, `UserAdmin`, `TeacherService`, and
   `ImportPipeline` accept `IUnitOfWork?` and do:

   ```csharp
   if (_unit is null) { await work(ct); } else { await _unit.ExecuteAsync(work, ct); }
   ```

   See `LoginService.cs:283`, `UserAdmin.cs:331`, `TeacherService.cs:243`, and
   `ImportPipeline.cs:748`. In production the dependency is present, but the fallback is
   a silent non-transactional path.

   **Fix:** require `IUnitOfWork` in the constructor. For tests, use a real
   `EfUnitOfWork` or a `NoTransactionUnitOfWork` that throws; do not make “no
   transaction” a valid default.

3. **`IGradeStore` default members silently degrade (P1/P2).** `GradeStore.cs:82–140`
   defines defaults that return empty/null:
   - `CountAsync` falls back to `ListByYearAsync().Count`
   - `ListImportCellsAsync` returns an empty list, so the NotesCC validator treats every
     cell as new
   - `ListUnresolvedTeacherAsync` and `ResolveTeacherAsync` return empty
   - `SaveManyWithResultsAsync` returns an empty undo ledger
   - `FindByIdAsync` returns `null`

   `EfGradeStore` implements all of them, so production is fine today. But any test
   double or future adapter silently loses behavior. This is exactly how data-loss bugs
   start.

   **Fix:** split optional capabilities into separate interfaces (`IGradeImportCellStore`,
   `IGradeUndoStore`, `IGradeTeacherResolutionStore`) or make the defaults throw
   `NotSupportedException`. Never return empty for “unknown”.

4. **Error-model fragmentation (P2).** There are at least five patterns:
   - `UserFacingException` subclasses (`AbsenceValidationException`,
     `AuthorizationException`, `CycleAccessException`, `ApplicationValidationException`,
     `UserAdminException`)
   - plain `Exception` families (`ImportTemplateException`, `ImportReadException`,
     `ImportCommitException`, `Timetable*Exception`)
   - result records
   - `bool` returns
   - raw error-code strings

   **Fix:** define one `AppError` record (code, message key, args, severity) and a
   `Result<T>` for Application boundaries. Map exceptions once in App (via
   `ICommandErrorSink`). Keep `UserFacingException` only for unexpected failures that
   must reach the user.

5. **Business logic in services (P2).** The largest files are
   `FetTeacherMappingService` (1,091), `TeacherPerformanceService` (911),
   `ImportPipeline` (893), `TimetableValidator` (689), `AbsenceService` (685),
   `ImportPreflight` (679), `PprTeachersValidator` (563), `FetSubjectMappingService`
   (538), `FetTimetableCommitter` (479), and `AbsencesValidator` (479). Some of this is
   orchestration, but a lot is domain policy.

   **Fix:** extract calculators/policies into Domain (`AbsenceRollupPolicy`,
   `TeacherPerformanceCalculator`, `FetTeacherMappingPolicy`). Split `ImportPipeline`
   into read → validate → stage → commit → report stages with an `ImportContext`. This
   also makes the tests much smaller.

6. **Duplicated `RequireSchoolYearAsync` (P2).** It is copy-pasted in six files:
   `CompensationService`, `DailyReportService`, `InspectorService`,
   `StaffAttendanceService`, `TagNoteService`, and `AssignmentReview`. **Fix:** add
   `ISchoolYearProvider.RequireActiveAsync()` or a small `ActiveSchoolYear` service.

7. **Silent catch blocks (P2).** There are 44 `catch` blocks in Application; several
   return defaults without logging. **Fix:** log at the boundary with an error ID, or use
   a shared `IAppLogger` callback. Add an architecture test for empty `catch` blocks.

8. **Last-admin invariant (P2).** `UserAdminService` uses a static `SemaphoreSlim` and a
   count check (`UserAdmin.cs:96`, `:181`, `:220`). That is process-local; the
   single-instance mutex helps, but there is no DB-level guarantee. **Fix:** re-check
   inside a `BEGIN IMMEDIATE` transaction, or enforce with a trigger/constraint. Add a
   two-service concurrency test.

9. **Localization bypass (P2).** Application has 959 Arabic string literals across
   71/174 files, while the App has 443 resx keys. **Fix:** Application should return
   codes/keys; App should localize. Migrate the services that surface UI messages first
   (`AbsenceService`, `UserAdmin`, `ImportPipeline`, `StudentRiskEngine`).

10. **`ImportPipeline` size (P2).** 893 lines is manageable but at the limit. Split it
    before adding another format.

---

## 3. Infrastructure

### 3.1 Persistence

**Strong:** UTC converters, global soft-delete filters, closed-year backstop, audit
interceptor with redaction, 41 migrations, 72 `AsNoTracking` uses, and `AmbientDbScope`
for unit-of-work leasing.

**Improve**

1. **`Pencil2DbContextFactory.CreateDbContext()` rebuilds `DbContextOptions` on every
   call** (`Pencil2DbContextFactory.cs:125–138`). Build the options once in a
   `Lazy<DbContextOptions<Pencil2DbContext>>` and reuse them; the interceptors can be
   singletons. This matters in import loops and absence queries.
2. **`EfAbsenceRepository.ListByYearAsync` loads the whole year and filters sections in
   memory** (`EfAbsenceRepository.cs:29–106`). Push section/student filters into SQL and
   add composite indexes such as `(school_year, cycle_code, section, student_code)`.
   Measure with a 2,000-student fixture.
3. **`AmbientDbScope` shares a `DbContext` through `AsyncLocal`** (`AmbientDbScope.cs`).
   A `DbContext` is not thread-safe; parallel queries inside a unit can corrupt state.
   Document “one flow, sequential”, or add a debug counter that throws on concurrent use.
   Outside a unit, prefer per-operation contexts.
4. **Optional `snapshotAccessor`** in `Pencil2DbContextFactory` / `Pencil2DbContext`
   means the closed-year backstop is silently off when no calendar is registered. Make
   it required, or use a deny-by-default snapshot. `AddPencil2Data` currently passes
   `null` if `ISchoolCalendar` is missing (`ServiceCollectionExtensions.cs:46–53`).
5. **Migrations:** add `dotnet ef migrations has-pending-model-changes` to CI and a test
   that applies all migrations to an empty DB and to a previous-schema fixture. Consider
   squashing pre-release.
6. **Query hygiene:** audit the remaining read-only queries for `AsNoTracking`; 72 is
   good, but the number should grow with the repository surface.

### 3.2 Security

**Strong:** SQLCipher key applied as the first operation on every connection, provider
pinning (`AssertCipherProvider`), PBKDF2-SHA256 600k with a 2M cap, legacy scrypt
verification, 160-bit recovery key, DPAPI + AES-GCM key slots, atomic `keys.json` save
via temp + flush + `File.Replace`, audit redaction, and encrypted backups with a SHA-256
manifest.

**Improve**

1. **Key-file ACL (P2).** No explicit DACL on `keys.json`, backups, or the data directory
   was found. `%LOCALAPPDATA%` is per-user, but backups copied elsewhere are not
   protected. Set an owner-only DACL on the key file and backup directory, and add a
   test. Document the threat model: DPAPI CurrentUser means any process running as the
   user can decrypt if it can read the file.
2. **CLI overrides (P2).** `AppHostFactory` calls `AddCommandLine(args)`
   (`AppHostFactory.cs:62`), so a shortcut can set `DbPath` or
   `Encryption:Enabled=false`. In Release, ignore security-sensitive keys from the
   command line or require an explicit `--dev` flag. Validate that encryption is on
   unless the environment is Development.
3. **Backup integrity vs authenticity (P3).** The SHA-256 manifest detects corruption,
   not tampering. If tampering is in scope, add an HMAC keyed from the key file;
   otherwise document the limitation.
4. **Audit redaction coverage (P2).** Verify every secret property (`PasswordHash`,
   recovery slots, tokens) is annotated with `IsAuditRedacted`. Add an architecture test
   that scans property names for `Password|Secret|Token|Key` and requires the annotation.
5. **Logging PII (P2).** Serilog file logs may contain student names/IDs. Add a redaction
   enricher, retention policy, and a test that log templates do not include sensitive
   fields.
6. **Code signing (P2 for distribution).** Sign the published executable and publish
   SHA-256 checksums. The current `.pubxml` is self-contained and ReadyToRun, which is
   good.
7. **Single-instance mutex (P3).** Ensure it is per-user, not global, and released on
   crash. It is a key part of the “one writer” assumption.

### 3.3 Import / parsing

**Strong:** `SafeXml` prohibits DTDs and enforces 20 MB / 40M-character limits;
`CsvReader` has UTF-8/Windows-1256 fallback and rejects `U+FFFD`; the importer rolls back
on failure and records per-row rejects; commands are prepared.

**Improve**

1. **`XlsxReader` has no size/row/column/zip limits (P1).** `XlsxReader.cs:49–89` does
   `new XLWorkbook(path)`, takes `RangeUsed()`, then loops `1..lastRow` × `1..lastCol`
   calling `worksheet.Cell(r, c)`. A large or crafted workbook can exhaust memory/CPU.
   Add:
   - `FileInfo.Length` cap (e.g., 50 MB) before opening
   - row cap (e.g., 100,000) and column cap (e.g., 256)
   - zip-entry size cap
   - `RowsUsed()` / `CellsUsed()` instead of the full rectangle
   - cancellation checks inside the loop

   Add fuzz/property tests for malformed and oversized workbooks.
2. **Apply the same caps to `XlsReader` and `CsvReader` (P2).** Cap rows and field
   length; reject NUL/control characters; keep encoding detection explicit.
3. **Duplicate header mapping (P3).** `XlsxReader` duplicates `MapCanonicalKeys` with a
   no-op line. Share `MassarTemplateMatcher` across readers.
4. **Two FET parsers (P2).** `Infrastructure/FetParser/FetXmlParser` and
   `ImportCenter/Readers/Fet/FetDocumentParser` both exist. Consolidate or mark one
   legacy; add a parity test before deleting.
5. **Fuzz the import boundary (P2).** Malformed XML/XLSX/CSV, zip bombs, duplicate
   headers, huge cell values, mixed encodings.
6. **`AttadbirImportService` (P3).** It is a concept map only, G0-gated. Keep it behind
   a feature flag and document that it is not shipped.

### 3.4 Reporting

`ReportCatalog` exists, but `IReportRenderer` is still `UnavailablePort`
(`AppComposition.cs:230`), and QuestPDF lives only in `tools/PdfSpike`. If reports are a
core feature, this is a product gap (P1), not a code-quality issue. Implement
`QuestPdfReportRenderer` behind the port, start with the semester report and transcript,
and add golden PDF tests (text extraction or hash). If reports are not core, hide the
pages and document that.

---

## 4. App / WPF

**Strong:** MVVM architecture tests enforce toolkit commands, no hand-rolled `ICommand`,
no fire-and-forget, and an allowlist for the six `async void` handlers. No static events.
Page activation/cancellation is modeled. `ValidateOnBuild` / `ValidateScopes` are on.

**Improve**

1. **Restore the build (P0).** See the top section. After deleting the duplicate
   declarations, register `JsonTimetableQuery`:

   ```csharp
   services.AddTransient<ITimetableQuery, JsonTimetableQuery>();
   ```

   and remove `AddUnavailable<ITimetableQuery>()`. Add a DI test that resolves the
   timetable page and `DailyAbsencesViewModel`.
2. **Oversized view-models (P2).** `ImportCenterViewModel` 1,468 lines,
   `StaffAttendanceViewModel` 1,051, `StageRulesViewModel` 989, `DailyAbsencesViewModel`
   985. Extract child VMs/coordinators: file selection, validation report, commit, undo;
   attendance grid; rules editor. Each child gets its own tests.
3. **`AppHostFactory` content root (P2).** `Host.CreateDefaultBuilder` uses the current
   working directory, and `AddJsonFile("appsettings.json")` is relative to it
   (`AppHostFactory.cs:56–62`). A shortcut launched from `System32` will not find the
   file. Use:

   ```csharp
   Host.CreateApplicationBuilder(new HostApplicationBuilderSettings
   {
       ContentRootPath = AppContext.BaseDirectory,
       Args = args,
   })
   ```

   and restrict command-line overrides in Release.
4. **No per-page DI scope (P2).** `NavigationService` resolves the VM from the root
   provider (`Navigation.cs:296`) and disposes the previous VM (`:313`). Repositories are
   transient with an ambient scope, so this works today, but any scoped registration
   becomes a singleton in disguise. Create an `IServiceScope` per page and dispose it on
   navigation, or add an architecture test that forbids scoped registrations.
5. **`App.xaml.cs` (357 lines) and `Session.cs` (402 lines) (P3).** Extract
   startup/shutdown/backup coordination and split session state from the cycle catalog.
   Move the Arabic cycle labels in `Session.cs` to resx.
6. **`async void` (P3).** The six are allowlisted, but
   `StudentCardDialog.OnDataContextChanged` is an `async void` event that can race.
   Convert to `Loaded` + `AsyncRelayCommand`, or guard with a cancellation token.
7. **`NotConfiguredPrintService` (P3).** The generic print service is a no-op
   (`AppServices.cs:80`). Ensure no page uses it, or implement it.
8. **Unavailable ports (P1 product gap).** `IOrientationRepository`,
   `IStageTransitionRepository`, `ITimetableQuery`, `IExamScheduleService`,
   `IReportRenderer`, and `IStudentStatusExcelExporter` are still `UnavailablePort`.
   `ModuleAvailabilityDriftTests` guards the declarations, but pages may be hidden.
   Prioritize timetable query (in progress) and report renderer; document the rest.

---

## 5. UI design system

**Strong:** `Tokens.xaml` plus light/dark `Colors.*`; zero hardcoded colors or font-size
literals in App XAML; 202 `DynamicResource` uses; 529 `AutomationProperties`; 112
`FlowDirection` uses; reduced-motion support; bundled fonts with `OFL.txt`;
`XamlDesignRulesTests` ratchets R1–R9. This is genuinely good.

**Improve**

1. **Localization (P2).** 38/39 App XAML files contain Arabic attribute values (1,497
   matches), and App C# has 613 Arabic string literals across 54 files. Only 443 resx keys
   exist. Migrate page by page to a `{loc:Loc Key}` markup extension or localized
   bindings. Add an architecture test that `Text` / `Content` / `ToolTip` do not contain
   Arabic literals, with a shrinking allowlist.
2. **Accessibility (P2).** 529 automation properties is a strong start. Add a HighContrast
   theme, focus-order tests, keyboard-only navigation, screen-reader labels for every
   icon-only button, and a 200% DPI/zoom check. `FocusVisualStyle` /
   `KeyboardNavigation` / `HighContrast` currently appear only 27 times.
3. **RTL/LTR (P2).** Test the French/LTR layout as a first-class case; avoid fixed
   widths; rely on `FlowDirection` inheritance; mirror directional icons where needed.
4. **Theming (P3).** Verify no color uses `StaticResource` (theme switches will not
   update); add a test that toggling the theme changes key brushes.
5. **Motion (P3).** Ensure every animation honors `Pencil.ReducedMotion`; add a test.
6. **Empty/loading/error states (P2).** Standardize a `StateOverlay` control and use it
   across pages. This will also reduce VM size.
7. **Design docs (P3).** Add a short `docs/design-system.md` with tokens, rules, and the
   contribution guide; `design-system-plan.md` is not enough as a reference.

---

## 6. Tests

**Strong:** 2,073 `[Fact]`/`[Theory]` methods (604 App, 853 Application, 585
Infrastructure, 31 Domain), 0 skipped. Architecture tests cover MVVM, logging, XAML
rules, module availability, and authorization. Golden fixtures are pinned by SHA-256.
Real SQLCipher integration tests exist.

**Improve**

1. **Domain coverage is thin (P1).** 8 files / 31 methods for the highest-risk rules. Add
   property-based tests for `GradeValues`, `GradeBands`, `StudentAverages`,
   `AbsenceMonth`, and `SchoolYearStateEvaluator`; add golden parity for stage rules.
   Target ≥80% line/branch coverage on Domain.
2. **Inverted pyramid (P2).** Most tests are App/VM tests. Move logic tests down to
   Domain/Application; keep App tests for wiring and UX.
3. **No coverage gate (P2).** Add `coverlet` / `dotnet-coverage` with thresholds (Domain
   80%, Application 70%, Infrastructure 60%) and upload the report in CI.
4. **Fuzz tests (P2).** Import readers, malformed XML/XLSX/CSV, zip bombs, huge cell
   values.
5. **Migration tests (P2).** Apply all migrations to an empty DB and to a
   previous-schema fixture; assert no pending model changes.
6. **Concurrency tests (P2).** Last-admin, import idempotency, ambient unit-of-work. Use
   `Task.WhenAll` and assert one winner.
7. **Architecture tests are regex-based (P3).** They can be bypassed by string
   concatenation or aliases. Supplement critical rules with Roslyn analyzers: no
   `async void`, no hardcoded colors, no Arabic literals in XAML, no `Permissive*` in
   `src/`, no `IGradeStore` default members.
8. **Performance tests (P3).** Import 2,000 students/100 teachers, absence list, context
   creation. Add a BenchmarkDotNet gate or at least a smoke test.

---

## 7. Build, CI, repo, docs

**Strong:** `Directory.Build.props` has nullable, warnings-as-errors, analyzers,
deterministic builds, and `EnforceCodeStyleInBuild`. Central package management is in
place. `.editorconfig`, `global.json`, `app.manifest`, and `win-x64.pubxml` exist. CI
builds and tests on `windows-latest` and uploads TRX.

**Improve**

1. **CI gaps (P2).** The workflow is build + test only. Add:
   - NuGet cache (`~/.nuget/packages`)
   - coverage collection and threshold
   - `dotnet format --verify-no-changes`
   - `dotnet ef migrations has-pending-model-changes`
   - `dotnet list package --vulnerable --include-transitive`
   - publish artifact + SHA-256 checksum
   - code signing (when you have a certificate)
2. **`global.json` (P3).** `rollForward: latestFeature` with `10.0.100`, while CI uses
   `10.0.x`, can drift. Pin `latestPatch` or document the intent.
3. **`build.ps1` (P3).** It kills `testhost*` and `Pencil2.App*` at start
   (`build.ps1:14`). That is destructive if the app is open. Gate it behind `-Force` or
   remove it.
4. **Versioning (P3).** `Version` is hardcoded to `0.1.0`. Use MinVer/GitVersion or set
   it in CI; surface `InformationalVersion` in the About box.
5. **Repo hygiene (P3).** Root has `diag.txt`, `diag.host.*.txt`,
   `Screenshot 2026-10-31 214030.png`, and several large review `.md` files. Move reviews
   to `docs/reviews/`, diagnostics/screenshots to `docs/artifacts/` (or delete), and add
   the patterns to `.gitignore`.
6. **Docs (P2).** AGENTS.md expects domain docs; no `GLOSSARY.md` or `docs/adr/` index
   was found. Add both. Mark the 2026-10-18/19 reviews as superseded, and add a single
   `docs/reviews/README.md` with status per finding.
   `docs/dotnet-migration/status.md` is good; keep it current.
7. **Layering leak (P2).** `StartupCoordinator` imports
   `Pencil2.Infrastructure.Data.Absences`, `Grades`, `Lookups`, and `StageRules`
   directly. Extract an `IDatabaseBootstrapper` / `IReferenceDataSeeder` port so App only
   composes, not seeds.

---

## Suggested sequence

### Today

1. Fix the duplicate timetable declarations and register `JsonTimetableQuery`.
2. Run `dotnet build` and the full suite; record the real baseline.
3. Add a DI test that resolves the timetable page and `DailyAbsencesViewModel`.

### Week 1

1. Make `IAcademicWriteGuard` and `IUnitOfWork` required; move permissive snapshots to
   tests.
2. Split `IGradeStore` optional capabilities; make defaults throw.
3. Unify `Round2` and add boundary tests.
4. Add `XlsxReader` limits + fuzz tests.
5. Add coverage, migration check, and vulnerability scan to CI.

### Weeks 2–4

1. Introduce `AppError` / `Result<T>` and migrate the top five services.
2. Split `ImportCenterViewModel`, `StaffAttendanceViewModel`, `StageRulesViewModel`, and
   `DailyAbsencesViewModel`.
3. Start the localization pilot on one page and one service.
4. Raise Domain tests to the 80% target.
5. Add key-file ACLs and log redaction.

### Later

1. Implement the report renderer (or hide report pages).
2. Finish the remaining unavailable ports.
3. Code signing and release artifacts.
4. Migration squash and performance benchmarks.

---

## Method and limitations

- Ten review lanes were planned: Domain, Application, Persistence, Import/parsing,
  Security, App/WPF, UI design system, Tests, Architecture/build/CI, and
  Docs/migration parity.
- Two completed as subagent runs (Domain, Application). The other eight hit the
  provider's free-usage limit and were completed inline by the same reviewer.
- Findings are based on source reading and static counts. The Release build currently
  fails on the uncommitted timetable rebuild, so the test suite was not executed.
- No source files were modified during the review. This document is the only new file.
