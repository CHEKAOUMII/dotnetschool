# Full-codebase code review — 2026-10-31

- **Branch:** `school-architecture` (working tree, including uncommitted changes)
- **Scope:** the whole `dotnet/` solution — Pencil2.Domain, Pencil2.Application, Pencil2.Infrastructure, Pencil2.App, Pencil2.UI, the four test projects, and solution-level build config (~824 C#/XAML files)
- **Method:** two-axis review (**Standards** / **Spec**) run as seven parallel sub-agents over partitioned scopes, aggregated here without cross-axis merging or reranking. This is a sampled review, not a line-by-line read; per-area coverage statements are in Appendix A.
- **Excluded:** anything tooling already enforces (`Nullable`, `TreatWarningsAsErrors`, .NET analyzers `Recommended`, `EnforceCodeStyleInBuild` — see `dotnet/Directory.Build.props`).

## 1. How to read this report

The two axes are deliberately separate and must not be ranked against each other:

- **Standards** — does the code conform to the repo's documented standards and (as a judgement-call baseline) Fowler's smell catalogue?
- **Spec** — does the code faithfully implement the specs it claims to implement?

Severity classes used below:

- **Hard** — violates a documented standard or spec requirement. A documented repo standard always overrides the smell baseline.
- **Judgement call** — a baseline smell or a risk worth a look; never a hard violation on its own.

Finding IDs: `S-nn` = Standards, `P-nn` = Spec. Where two sub-agents disagree on a fact, the conflict is flagged inline rather than silently resolved (see S-03).

**Standards sources used** (no `CODING_STANDARDS.md`/`CONTRIBUTING.md` exists in this repo):

- `docs/dotnet-migration/decisions.md` — numbered decisions (`D-*`), treated as binding
- `docs/dotnet-migration/rules/absence.md`, `rules/catalog.md` — business rules
- `docs/dotnet-migration/school-architecture-plan.md` — "Ground rules (every task)"
- `docs/dotnet-migration/mapping.md` — table mapping verdicts
- `dotnet/docs/architecture-review-2026-10-18.md`, `dotnet/docs/code-review-2026-10-19.md` — prior reviews (already-accepted positions not re-reported)

**Spec sources used:**

- `docs/dotnet-migration/school-architecture-plan.md` (the current branch's driver)
- `docs/dotnet-migration/mapping.md`, `rules/*`, `status.md`, module plans (`staff-section-rebuild-plan.md`, `staff-students-pages-reconstruction-plan.md`, `absence-import-plan.md`)
- `.scratch/student-profile-rebuild/spec.md` + `issues/*.md`
- `legacy/*.js` as legacy behaviour reference

## 2. Executive summary

| Axis | Findings | Hard | Worst issue in this axis |
|---|---|---|---|
| Standards | 32 (7 hard, 25 judgement calls) | 7 | **S-01** — profile `data_json` (health/psych notes, ≤16 KB) is written **unredacted** into `audit_log` on every create and modify |
| Spec | 23 (10 missing/partial, 6 scope creep, 6 looks-wrong, 1 informational) | — | **P-06 / P-13** — the closed-year write gate **fails open** whenever `AcademicWriteGuard` isn't DI-injected: 9+ services and `GradesViewModels.cs:402` silently fall back to a permissive snapshot, contradicting D-SA11's "single gate" (flagged independently by three sub-agents) |

Counts by standards sub-area: Domain+Application 10 (2 hard), Infrastructure 7 (2 hard), App+UI 9 (3 hard), tests+build 6 (0 hard).
Counts by spec sub-area: school-architecture plan 7, migration parity 6, student-profile rebuild 10.

## 3. Standards findings

### 3.1 Hard violations (documented standards)

#### S-01 — Profile JSON enters the audit log unredacted *(Infrastructure)*

- **Location:** `dotnet/src/Pencil2.Infrastructure/Data/StudentProfileDataConfiguration.cs:18`; same gap in `StudentRiskSnapshotConfiguration.cs` (lower severity). Serialisation happens at `AuditSaveChangesInterceptor.cs:381` and `:405`.
- **Rule:** `dotnet/src/Pencil2.Domain/Profile/StudentProfileData.cs` — "Profile contents can contain sensitive notes and must not enter audit payloads"; `school-architecture-plan.md` ground rule 7 makes both new entities `IAudited`; redaction mechanism already exists (`AuditRedaction.cs`, D-HP4 precedent).
- **What:** `DataJson` never gets `IsAuditRedacted()`, so the interceptor serialises the full `data_json` payload — health/psychological notes, up to 16 KB — into `audit_log` on **every** Created row and inside **every** Modified diff.
- **Fix:** apply `IsAuditRedacted()` to `DataJson` (and the risk-snapshot payload); add a round-trip test asserting the redaction. Note: existing `audit_log` rows already contain unredacted payloads — remediation needs to consider purging/rewriting them, not just the code change.

#### S-02 — D-ERF5 broken on the profile import path *(Infrastructure)*

- **Location:** `dotnet/src/Pencil2.Infrastructure/Importer/SqliteImportTarget.cs:343` (`Set("$data", row.GetValueOrDefault("data_json") ?? "{}")`); the catch at `:356-358`; contrast `ResolveValue` at `:685-693` and the main-path error reporting at `:275-283`.
- **Rule:** D-ERF5 (NULL-coercion accounting); the file's own header promise — errors "reported with table/key context" (H23).
- **What:** a NULL `data_json` is silently filled with `"{}"` into a NOT NULL column **without** incrementing `_nullCoercions`; a NULL `$tab` fails opaquely; the catch drops `ex.Message`/the error code that the main path reports.
- **Fix:** route profile rows through `ResolveValue`; preserve table/key context and the error code in the catch; count the coercion.

#### S-03 — D-SP7 half-landed: axis F absent from the risk engine *(Domain/Application)* — ⚠ conflicting readings, verify before acting

- **Location (as reported):** `dotnet/src/Pencil2.Domain/Profile/Risk.cs:28-32` (weights still A .30/B .30/C .15/D .15/E .10), `Risk.cs:116-124` (`RiskLayer2` has no F member), `StudentRiskEngine.cs:49-62` (composites A–E only).
- **Rule:** D-SP7 axis F (`100 − alignment`) with weights A .25/B .25/C .15/D .15/E .10/F .10.
- **⚠ Conflict:** the standards agent read these values as absent; **two spec agents independently report axis F and the new weights present** at `Risk.cs:28-33,97` and `StudentRiskEngine.cs:49-65`, matching legacy `student-profile.js:2506-2549`, with tests (`RiskGuidanceTests.cs`, `riskParityTests.cs`). The most likely explanation is a committed-vs-working-tree reading difference.
- **Action:** verify the working tree; if axis F is present and committed, close this finding and keep only the owner-confirmation question (P-11).

#### S-04 — D-SA1 state-model inconsistency in `SchoolCalendarService` *(Application)*

- **Location:** `dotnet/src/Pencil2.Application/Calendar/SchoolCalendarService.cs:77` vs `:103`.
- **Rule:** D-SA1 — a year with `ClosedAt` + `ReopenUntil` is **Reopened**, hence writable.
- **What:** the uncommitted `CloseYearAsync` correctly treats `ClosedAt`+`ReopenUntil` as Reopened, but `UpdateYearDatesAsync` still refuses on `ClosedAt.HasValue` — a Reopened (writable) year now gets `YEAR_DATES_LOCKED`.
- **Fix:** `UpdateYearDatesAsync` should use the same state evaluator; add a test for date edits on a reopened year.

#### S-05 — D-SP3 not implemented in the UI: closed year doesn't disable «حفظ الكل» *(App)*

- **Location:** `dotnet/src/Pencil2.App/StudentProfile/StudentProfileViewModel.cs:67`; `StudentProfileView.xaml:22`.
- **Rule:** `decisions.md:613` (D-SP3) — "A closed year disables 'حفظ الكل'".
- **What:** `SaveAllTabsAsync` is gated only on `!IsBusy`. The VM has no `IAcademicWriteGuard`/`IsReadOnly`, and the XAML binds no `IsEnabled`. The service-side guard exists, so the write is refused server-side — but the specified UI state is missing.
- **Fix:** expose `IsReadOnly` on the VM (from the calendar decision/guard, as other VMs do) and bind it to the save button; test it.

#### S-06 — Ground rule 10: user-facing text inline instead of Strings.resx *(App/UI)*

- **Location (new, in this change):** `dotnet/src/Pencil2.App/StudentProfile/StudentProfileViewModel.cs:200,209,249-261` ("تم الحفظ", "تم حفظ جميع البيانات ({0} تبويبات)"). Pre-existing same pattern: `GradesViewModels.cs:142,163,193,202,209,272,331-333`; also `SchoolCalendarService.cs:45,52,98,106`, `StudentRiskEngine.cs:287-292`, `Risk.cs:17`, and English toasts per D-EH3 (`ProfileService.cs:56-79`, `StudentCommands.cs:93`).
- **Rule:** `school-architecture-plan.md` ground rule 10 — user-facing text lives in `Strings.resx`.
- **What:** none of these exist in `Strings.resx` (419 keys checked, no match). Pervasive/legacy-parity pattern, so likely an accepted position for the pre-existing strings — but the **new** StudentProfile strings should not extend it.
- **Fix:** move the new strings to resx (`LocalizationParityTests` will then enforce them); batch the pre-existing ones as a separate accepted-debt decision if intentional.

#### S-07 — Ground rule 5: undeclared behaviour change in `Session` + role literal *(App)*

- **Location:** `dotnet/src/Pencil2.App/Services/Session.cs:113-118`.
- **Rule:** ground rule 5 — every behaviour change gets a `D-SA*` decision line; D-RF2 ("one capability model", spirit); `Roles.Admin` exists at `dotnet/src/Pencil2.Application/Auth/Roles.cs:10`.
- **What:** school-year persistence is silently changed to **admin-only** with no decision entry; the literal `"admin"` is used twice instead of `Roles.Admin`; role policy now lives in `AppSession` rather than the capability layer.
- **Fix:** record the decision (or revert); use `Roles.Admin`; consider moving the policy into the capability layer per D-RF2.

### 3.2 Judgement calls (smell baseline — 25 findings)

#### Domain + Application (7)

1. **Fail-open guard defaults (cross-cutting).** 14 services do `_guard = guard ?? new AcademicWriteGuard(actor, () => Permissive…Snapshot)`: `AbsenceService.cs:68`, `ProfileService.cs:166`, `StudentCommands.cs:41`, `TeacherService.cs:96`, `ImportPipeline.cs:270`, `GradeStore.cs:164`, `GradeImportUndoService.cs:64`, etc. D-SA11 makes `AcademicWriteGuard` the single gate; a silently permissive default contradicts the fail-closed posture (D-ERF2) and D-HP12's "constructor fallbacks are gone" precedent. A missed DI registration disables closed-year refusal with no signal. *(Also reported on the spec axis — see P-06/P-13.)*
2. **Duplicated Code.** `StudentAverages.BuildSubjectAverages` (`StudentAverages.cs:175-197`) keeps a private copy of the dedup (`subject||semester`) + group-by shape just extracted into `StudentGradeGrouping.cs:8-36`; four permissive-snapshot copies (`GradeStore.cs:272`, `GradeImportUndoService.cs:213`, `AbsenceService.cs:776` vs `PermissiveSchoolYearCalendarSnapshot.cs`).
3. **Global mutable state.** `AbsenceRanges.Holidays` (`Domain/Absences/AbsenceRanges.cs:23`) is a public mutable `HashSet` consumed as a default by `AbsenceService.cs:67`.
4. **Silent degradation.** `StudentProfileQuery.cs:47-50,59-62,87` swallow all exceptions (empty catch at `:87`) without logging — D-EH7 narrowed empty catches elsewhere.
5. **Speculative parameter.** `GetAllTabsAsync` takes `cycleCode` then demands it equal the actor's (`ProfileService.cs:169-185`); per D-HP9 the cycle should come only from the provider. Similarly `SaveTabRequest.UpdatedBy` is caller-supplied identity (accepted by D-RF15, but inconsistent).
6. **Port default throw.** `StudentPorts.cs:33` DIM `=> throw new NotSupportedException()` — unclassified failure, unique pattern among ports.
7. **Long Method.** Uncommitted `ImportPipeline.CommitAsync` nests guard/source/review/commit in try-in-try (~90 lines).

#### Infrastructure (5)

8. **Shotgun Surgery.** "Profile import" knowledge is scattered string literals — `ElectronDbImporter.cs:318`, `SqliteImportTarget.cs:203`, rename map `ImportTables.cs:119`, bound-column `LookupResolveTables.cs:114`. The binding is keyed only on `student_profile_data`, not the v2 source name; correctness rests on `WriteBatchAsync` intercepting by source name — fragile.
9. **Duplicated Code / D-RF26 drift.** `WriteProfileBatchAsync` (`SqliteImportTarget.cs:291-364`) builds a fresh, unprepared command per batch instead of the prepared-command pattern, and never bumps `_commandBuildCount`/`_prepareCallCount`, so the Task 20 benchmark counters silently undercount; reject/bookkeeping duplicated from `WriteBatchAsync`.
10. **Duplicated knowledge.** `ck_profile_tab_key` (`StudentProfileDataConfiguration.cs:12`) restates `ProfileTabs.Keys`; adding a tab needs two edits or a silent CHECK rejection.
11. **Inconsistent error contract.** `EfProfileRepository.cs:27-55` returns `false` for two distinct failures (unknown enrollment vs foreign-cycle row) while `SaveRiskSnapshotAsync` throws raw `InvalidOperationException` with user-facing text (`:64`, `:71`) — D-EH1 expects `UserFacingException`.
12. **Minor.** `EfStudentRepository.cs:465` syncs `using` on the lease where the file's convention is `await using`; `Pencil2DbContext.cs:40-43` and `ApplyUtcTextConventions` (`Pencil2DbContext.Modules.cs:147`) are two mechanisms for one UTC-TEXT rule. (Migration 0014, the model snapshot, `ClosedYearBackstop`, and lease/UoW plumbing are clean.)

#### App + UI (6)

13. **Temporal coupling / Data Clump.** `StudentsListViewModel.cs:542-564` navigates, then pokes `profile.StudentCode/SchoolYear/CycleCode` and calls `LoadAsync` manually. D-SP8 says navigation passes only the student code; settable `CycleCode` duplicates session state the VM already reads at `StudentProfileViewModel.cs:188`.
14. **Repeated Switches + Primitive Obsession.** `GuidanceTabViewModel.cs:193-221` — three parallel switches (`GetGrade`/`SetGrade`/`SourceId`) over the same 8 keys; one map would serve. `LinkedFromGrades` is a `double?` used as a bool flag.
15. **Duplicated Code.** `SaveTabRequest` construction repeated in `StudentProfileViewModel.cs:206` and `:232`.
16. **Divergent Change.** `ImportCenterViewModel` is one class over 4 partial files (~3,500 lines) covering students/status/staff/FET/absences flows; `Context { get; set; }` (line 313) is a public mutable data clump.
17. **Silent catch.** `GradesViewModels.cs:207-210` bare `catch (Exception)` sets canned text without logging — tension with D-EH7/D-HP13 "grades command failures reach the sink" (pre-existing).
18. **Blame noise.** `ImportCenterViewModel.cs` diff is 3,012 lines of line-ending churn for 4 real lines.

#### Tests + solution config (6)

19. **Duplicated Code.** `tests/Pencil2.App.Tests/TestDb.cs` and `tests/Pencil2.Infrastructure.Tests/TestDb.cs` are byte-identical (except namespace); same for `SqliteProviderInit.cs` in both. A `Pencil2.TestSupport` project would stop the third copy.
20. **Duplicated Code.** Four "locate repo root" implementations: `MvvmArchitectureTests.cs:306`, `TaskDelayAllowlistTests.cs:119`, `TestSupport/SolutionPaths.cs:13` (same caller-file walk), plus the `../../..` walk in `LocalizationParityTests.cs:15`. `SolutionPaths` already exists; the others should use it.
21. **Duplicated Code.** Pipeline fixture scaffolding: 10 `new ImportPipeline(` sites across 8 files in 3 projects (e.g. `ImportPipelineClosedYearTests.cs:194`, `ImportStageTokenTests.cs:137`); `LoadCases()` duplicated in `bmParityTests.cs:60` / `riskParityTests.cs:48`. GoldenGen `README:24` claims a shared `Golden.Load<T>()` helper that was never built.
22. **Loose benchmark marker.** `LookupBenchmarks.cs:32-34` tags `[Trait("Category","Benchmark")]` but nothing filters it: `build.ps1:31` runs `dotnet test Pencil2.sln` unfiltered, so seeding 2,000 encrypted students runs in every suite. (It does assert counts, never elapsed time, per D-RF26.) Add `--filter Category!=Benchmark` to `build.ps1` or drop the trait.
23. **Real-time dependency (minor).** `ShutdownCoordinatorTests.cs:243-253` `PumpUntil` bounds a dispatcher pump on wall-clock `DateTime.UtcNow`; it's a safety bound, not a timing assertion, but is the one remaining real-time dependency (D-RF31 spirit).
24. **Naming consistency.** 12 Golden files use camelCase (`bmParityTests.cs`) while the rest of the suite is PascalCase.
25. **Residuals already on record (not re-raised, listed for completeness):** M20 `EnsureCreated` in ~17 files; I-29 `net10.0-windows` for Domain/Application.Tests; M21 residual `ClearAllPools` documented at `RuleChangeLogSchemaTests.cs:302`. Also: `tools/PdfSpike` sits outside the sln (fine for a spike) but commits binary outputs (`output/*.pdf`, `*.png`).

## 4. Spec findings

### 4.1 Conformance to `school-architecture-plan.md` (branch driver)

**Verified done (Tasks 1–9).** Calendar data matches D-SA1 (`SchoolYearCalendar.CreateDefault`, 1 Sep→31 Jul; `SchoolYearStateEvaluatorTests` covers every named case incl. clock rollback and reopen expiry). Guard, backstop, imports, allowlists: `AcademicWriteGuard` (capability, cycle, fail-closed `YEAR_CLOSED`), `ClosedYearBackstop` (Added/Modified-original/Deleted, `SchoolYearRow`-only allowlist, fail-closed on missing snapshot, reflection test), `GradeService`/`GradeImportUndoService`/`AbsenceService`/`StudentCommands`/`CorrespondenceService`/`OrientationService`/`StaffService`/`CompensationService`/`StaffAttendanceService` route through `_guard.Require`; `GradesValidator`/`AbsencesValidator` evaluate per row; VMs use decisions for read-only state; `BulkWriteAllowlistTests` extends to `CommandText` with the named files (SqliteImportTarget, EfIdentityStores). `YearReopen`→principal with `AccessPolicyTests` theory. Startup refreshes the snapshot after migrations (`StartupCoordinator.MigrateAsync`) and before sign-in default-year selection (`Session.cs:100-110`). Required D-SA decisions (D-SA1/2/10/11/12/13) are recorded; `status.md` is current through Task 9.

**(a) Missing / partial**

- **P-01 — Migration-number collision (plan ground rule 7).** The plan reserves `0013` for Task 6, `0014` for Task 10 (SchoolTerms), `0015` for Task 14. The uncommitted `dotnet/src/Pencil2.Infrastructure/Migrations/20261030224635_0014_StudentProfile.cs` consumes the number reserved for Task 10. Not reconciled anywhere in `decisions.md`; the planned chain is impossible without renumbering. → Renumber the profile migration, or amend the plan and record the decision.
- **P-02 — Ground rule 1 precondition broken.** ~50 uncommitted changes mix a separate effort (StudentProfile rebuild, D-SP1–D-SP10, spec in `.scratch/student-profile-rebuild/spec.md`) with school-architecture files (`SchoolCalendarService.cs`, `ImportPipeline.cs`, `ImportStageStore.cs`, `decisions.md`, `BulkWriteAllowlistTests.cs`). Rule 1 requires the owner to commit or set these aside first.
- **P-03 — Tasks 10–25 not started** (expected; Task 5 correctly reported as Blocked on owner sign-off). *Informational.*

**(b) Scope creep**

- **P-04 — StudentProfile rebuild edits to Task 8/9 artifacts.** `ModuleAvailabilityDriftTests` vacuity bounds weakened 5→4 and 7→6; `BulkWriteAllowlistTests` entries justified "D-SA2/D-SP1".
- **P-05 — Uncommitted re-close behaviour with no decision line.** `SchoolCalendarService.cs:77` changes explicit re-close of a reopened year — correct per D-SA1, but it is a Task 9 behaviour change landing uncommitted with no `D-SA*` entry.

**(c) Implemented but looks wrong**

- **P-06 — Fail-open guard defaults.** `GradeStore.cs:164` and `ImportPipeline.cs:270` fall back to `PermissiveSchoolYearCalendarSnapshot` when no guard is injected, and `GradesViewModels.cs:402` sets `IsReadOnly = false` when `_guard` is null. DI always supplies the real guard, but any direct construction silently drops the closed-year rule, contrary to D-SA2's fail-closed intent. *(Same cross-cutting pattern as the standards finding in §3.2 item 1 and P-13 below.)*
- **P-07 — `AcademicWriteGuard.Evaluate` swallows all non-OOM exceptions** from `IActorProvider.Current` as `AUTH_REQUIRED` (`AcademicWriteGuard.cs:164`). Minor.

### 4.2 Migration parity (mapping.md / rules / status.md)

**Verified faithful (spot-checks passed):** absence monthly bounds match absence-import-plan §2 (`AbsenceService.cs:696-743`: dated 0–24h/0–31d, monthly 0–300h, 0.5-day steps); Phase C day rows + monthly recompute (`RecordDailySaveAsync` `AbsenceService.cs:209`; `ExpandCertificate` writes full-day/0-hour justified rows, `AbsencesViewModel.cs:116`); MERGE verdicts honored (`ImportTables.cs:114-120` v2→`student_profile_data`, v3→`system_tags`); DROP set honored incl. prefix match; closed-year gate consistently wired: guard registered (`AppComposition.cs:82`), preview + commit refuse (`ImportPipeline.cs:354/501/703`), per-row rejects (`GradesValidator.cs:129`, `AbsencesValidator.cs:184`), backstop in both `SaveChanges` overrides (`Pencil2DbContext.cs:60,67`), VMs disable saves (`GradesViewModels.cs:129-138`); 67 ClosedYear Application tests green.

**(a) Missing / partial**

- **P-08 — `teacher_absences` KEEP has no target table.** mapping.md KEEP: "teacher_absences … → entity, same concept." `TeacherAbsence` exists (`Domain/Teachers/StaffRecords.cs:11`) but no `ToTable("teacher_absences")` anywhere in Infrastructure — legacy rows land in `SqliteImportTarget.SkippedTables` (reported, not imported).
- **P-09 — `system_logs` → `audit_log` MERGE not implemented.** mapping.md: "system_logs → MERGE into new `audit_log` (F15)." `ImportTables.OrderedTables` lists `system_logs` (`ImportTables.cs:83`) but nothing maps it to `audit_log`; history is skipped, not merged. (`notifications`, verdict DROP, likewise still listed at `ImportTables.cs:82` — behaviorally dropped via skip.)
- **P-10 — RENAME `student_stage_transitions` → `StageTransitions` not mapped.** No entity/table yet (documented `UnavailablePort`; import skips).

**(b) Unrequested behaviour**

- **P-11 — Risk weights deviate from the catalog.** rules/catalog.md pins "weights A:0.30 B:0.30 C:0.15 D:0.15 E:0.10"; shipped `RiskConfig` defaults are .25/.25/.15/.15/.10/.10 (`Domain/Profile/Risk.cs:28-33`) per D-SP7 "pending owner confirmation." The golden test compensates by pinning legacy weights (`riskParityTests.cs:32`) — so parity holds only in tests, not the product default; axis-F rescaling (`StudentRiskEngine.cs:51-52`) changes legacy-shaped inputs. **Needs an owner decision.**
- **P-12 — Speculative guard codes.** `TERM_CLOSED`/`PERIOD_UNKNOWN`/`NOT_ASSIGNED` ("D-SA3, Task 11", "D-SA6, Task 15" — `AcademicWriteGuard.cs:17-24`) reference decisions not present in `decisions.md`.

**(c) Implemented but looks wrong**

- **P-13 — Guard fails open when un-injected.** D-SA11: "AcademicWriteGuard is the single gate." Every guarded service falls back to a permissive snapshot when the optional guard is null (`AbsenceService.cs:68`, `GradeStore.cs:164`, `ImportPipeline.cs:270`, +6 more); only DI registration (`AppComposition.cs:82`) prevents silent bypass. The EF backstop catches tracked writes, but capability-only id writes (`CompensationService.SetDoneAsync` `CompensationService.cs:168-172`, `MarkPrintedAsync` `CorrespondenceService.cs:89`) and direct-ADO importer writes have no closed-year check outside it — the latter is a documented exclusion (`ClosedYearBackstop.cs:30-32`), the former only the D-SA2 stopgap.

### 4.3 Student-profile-rebuild feature (`.scratch/student-profile-rebuild/`)

**Verified faithful.** D-SP1: single table + unique `(student_code, tab_key, school_year)`, importer v1/v2 merge with v2 wins and enrollment-cycle backfill (`EfProfileRepository.cs`, `SqliteImportTarget.cs:308-314`, tested `RepositoryRoundTripTests.cs:788-819`). D-SP2: async port, no `Task.Run` in the VM. D-SP3: snapshot only after an all-tabs-successful save, none on load/edit/closed year, InfoBar on failure (`StudentProfileViewModel.cs:315-339`, `ProfileSnapshotPolicyTests.cs` covers all five rules). D-SP4: derived flags port `bmAutoRiskFromTabs` exactly, not persisted (`RiskInputsBuilder.cs:20-52`). D-SP5/D-SP9: annual = mean of term averages, preliminary when term 2 ungraded, current year/cycle only (`StudentProfileQuery.cs:92-104`; D-SP9 example asserted `ProfileAnnualAveragesTests.cs:30-32`, `StudentProfileQueryTests.cs:67-73`). D-SP7: axis F `100 − alignment`, weight redistribution over A–E, weights in `RiskConfig` (`Risk.cs:33,97`, `StudentRiskEngine.cs:49-65`, `RiskGuidanceTests.cs`); `GuidanceAnalysis` thresholds 1.5/0/−2 → 88/72/48/28/60 match the JS at `student-profile.js:2506-2549`. D-SP10 chips present and tested. Catalog-vs-engine parity test exists (`ProfileCatalogParityTests.cs`).

**(a) Missing / partial** — all trace to open tickets 07–10; ticket statuses are honest:

- **P-14 — Ticket 07–10 gaps.** Spec §7 AC 1–2 / D-SP8: page still requires manual code, year, cycle input (`StudentProfileView.xaml:33-51`); VM exposes settable `CycleCode` (`StudentProfileViewModel.cs:103-107`); no navigation parameter, picker, or header-switch reload. AC 3: no header/personal-info/quick-stats/timeline UI renders `StudentProfileQuery` output. AC 9: no `StudentProfilePrintService` (ticket 09 not started). AC 10: no `Ui.Panel.Accent` tints (ticket 07). Also `docs/dotnet-migration/status.md` has no row recording tickets 02–06.
- **P-15 — Benign scope creep.** `SaveAllTabsAsync` re-validates content/actor unchanged during the save loop and refuses to clear dirty (`StudentProfileViewModel.cs:315-321`) — not requested by D-SP3; tested and reasonable. Preliminary marker, read-only and snapshot-error InfoBars already added to XAML ahead of ticket 07.
- **P-16 — Ticket 05 status stale.** Ticket 05 is `Status: claimed`, yet the entire ticket (engine axis F, builder, flags, `RiskTabViewModel`, snapshot policy, 150 ms debounce, tests) is done.
- **P-17 — Spec §1 complaint still literally true** until ticket 07: the cycle box shows the raw code (`secondary_o…`); the Arabic cycle label is nowhere in the code path yet.
- **P-18 — Cycle-mismatch path untested and unfriendly.** No test asserts `GetAllTabsAsync` rejects a VM cycle differing from the actor cycle (only the service-side check exists, `ProfileService.cs:180-183`), and the VM defaults `CycleCode` to empty, so pre-ticket-08 loads fail with Forbidden rather than loading.

## 5. Verified-compliant highlights

Things the review confirmed as correct, for balance:

- D1 absence delta rule (`AbsenceService.cs:307-370`); absence monthly bounds and certificate expansion match the import plan.
- D-SP9 annual averaging follows the decision; D-SP1/2/4/5/10 faithfully implemented; guidance thresholds match legacy JS exactly.
- D-RF2/D-HP9 authorization model clean in sampled services; `YearReopen` restricted to principal with tests.
- Closed-year write gate is wired end-to-end where the guard *is* injected: services, per-row validators, EF backstop (fail-closed on missing snapshot, with a reflection test), VM read-only state, import preview+commit; 67 ClosedYear tests green.
- `StudentGradeGrouping` extraction fixed a real three-way duplication.
- Importer MERGE/DROP verdicts honored; mapping prefix-match handling correct.
- Test suite: ground rule 4 (no underscore names, no suppressions) and D-RF31 (no literal `Task.Delay`) clean; allowlist scans carry staleness checks and decision citations; golden manifest SHA-256 pinning; CI workflow present; central package versioning in `Directory.Packages.props`.
- Prior-review items verified fixed: M19 idempotence, H13, I-08 `latestFeature`.

## 6. Open questions for the owner

These are decisions the findings raise; none can be resolved from code alone:

1. **Risk weights (P-11, S-03):** confirm D-SP7's new weights (A .25/B .25/C .15/D .15/E .10/F .10) vs the catalog's .30/.30/.15/.15/.10. Today parity with legacy holds only because the test pins legacy weights; the product default differs.
2. **Migration numbering (P-01):** renumber `0014_StudentProfile` to free `0014` for Task 10, or amend the plan and record the decision.
3. **Commit split (P-02):** land the StudentProfile rebuild separately from the school-architecture Tasks 6–9 changes, per ground rule 1.
4. **Guard default (P-06/P-13, §3.2 item 1):** make `IAcademicWriteGuard` a required constructor dependency (fail-closed at composition time) or keep the permissive default as an accepted position and record it.
5. **Audit-log remediation (S-01):** beyond adding `IsAuditRedacted()`, decide what happens to already-written unredacted `data_json` payloads in `audit_log` (purge/rewrite vs leave, given the DB is encrypted at rest).

## 7. Recommended follow-up order *within each axis* (not a cross-axis ranking)

- **Standards:** S-01 → S-02 → S-04 → S-05 → S-07 → S-03 (after verification) → S-06; then the cross-cutting guard-default decision; then smells opportunistically.
- **Spec:** P-13/P-06 → P-01 → P-02 → P-08/P-09 → P-16 → P-14 (already-tracked tickets 07–10) → P-11 (owner decision) → the rest.

## Appendix A — Method & coverage

Seven sub-agents ran in parallel on partitioned scopes; each read the standards/spec sources itself and reported with citations. Coverage statements, condensed:

1. **Domain+Application (standards):** all standards sources; Domain read in full (~3.4k lines); Application sampled (~8k of 24.7k) incl. all 12 uncommitted/new files, AbsenceService, StudentCommands, StudentCardQuery, StudentAverages, ProfileService, SchoolCalendarService, TeacherService, AccessPolicy, AcademicWriteGuard, BmScoringEngine, StudentRiskEngine, ImportPipeline, GradeStore, IHolidayProvider.
2. **Infrastructure (standards):** all uncommitted/new files read fully (profile config, EfProfileRepository, EfStudentRepository diff, ElectronDbImporter, SqliteImportTarget, ImportTables, 0014 migration + snapshot); sampled Audit (interceptor, redaction, retention), Data plumbing (DbContext, lease, scope, UoW, backstop, ModelBuilderExtensions, MigrationCatalog), repositories, LookupResolveStage, AttadbirImport, ImportCenter readers. Prior-review accepted positions not re-reported.
3. **App+UI (standards):** all 16 modified in-scope files via diff; full reads of StudentProfile VM + 6 tab VMs + GradesViewModels + PageRegistrations; sampled ImportCenter partials, Teachers/Students VMs, themes.
4. **Tests+build (standards):** all 4 csprojs, Directory.*.props, global.json, build.ps1, sln, tools/, .uitest/Driver.cs; full App.Tests/Architecture; shared helpers; all 9 uncommitted test diffs; ~20 test files read fully, greps across all ~250 test files.
5. **Migration parity (spec):** mapping verdicts spot-checked against entities/importer mappings; absence + catalog rules traced to enforcing code; status.md claims spot-checked; closed-year gate traced across all write paths.
6. **School-architecture plan (spec):** every task/phase requirement extracted from the plan and classified done/partial/absent with file/test citations; D-SA decision recording checked; status.md/review-fixes-plan cross-checked.
7. **Student-profile rebuild (spec):** spec, tickets 01–09, D-SP decisions checked against implementation and tests; legacy `student-profile.js` compared for parity thresholds.

**Limitations:** sampled review — not every file was read; findings cite only what agents opened. One factual conflict between agents (S-03) is flagged rather than adjudicated.
