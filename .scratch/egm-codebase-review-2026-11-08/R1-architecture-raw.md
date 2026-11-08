# Consolidated EGM Codebase Review: Sub-Agent R1 Report

**Reviewer ID**: R1  
**Target Repository**: `D:/Projects/dotnetschool` (Git HEAD `2b657fa6e3f010cf0944fec1f1bbf7d9e06a2863`, including uncommitted working-tree modifications)  
**Assigned Scope**: Application composition and service lifetimes, startup and shutdown coordination, `DatabaseLifecycle` turnstile and connection scoping, cross-layer boundaries, and legacy data backfill integration.  
**Review Mode**: REVIEW (code-first verification; read-only rules followed without build, test run, or state mutation).

---

## 1. Read Evidence

### Required Baseline Files (Read in Stated Order)
1. [`D:/Projects/dotnetschool/AGENTS.md`](file:///D:/Projects/dotnetschool/AGENTS.md) — Architecture conventions, agent roles, turnstile database lifecycle invariants, and review guidelines.
2. [`D:/Projects/dotnetschool/docs/agents/domain.md`](file:///D:/Projects/dotnetschool/docs/agents/domain.md) — Core business domains, school-year closure rules, correction plans, and stage-rule schemas.
3. [`D:/Projects/dotnetschool/GLOSSARY.md`](file:///D:/Projects/dotnetschool/GLOSSARY.md) — Canonical definitions: Raw Retention, Turnstile, GatedUnitOfWork, Stage Rules, ClosedYearBackstop.
4. [`D:/Projects/dotnetschool/docs/adr/0001-import-boundary-and-raw-row-provenance.md`](file:///D:/Projects/dotnetschool/docs/adr/0001-import-boundary-and-raw-row-provenance.md) — Raw row ingestion, provenance constraints, and storage boundaries.
5. [`D:/Projects/dotnetschool/docs/adr/0002-import-attempt-lifecycle-and-raw-retention.md`](file:///D:/Projects/dotnetschool/docs/adr/0002-import-attempt-lifecycle-and-raw-retention.md) — Retention window policies and atomic staging boundaries.
6. [`D:/Projects/dotnetschool/README.md`](file:///D:/Projects/dotnetschool/README.md) — System overview, multi-tier WPF architecture, and environment assumptions.
7. [`D:/Projects/dotnetschool/dotnet/src/README.md`](file:///D:/Projects/dotnetschool/dotnet/src/README.md) — Project layout, dependency hierarchy, EF Core DbContext lifetime rules.

### Persona and Document Standards (Attempted)
- `C:/Users/cheka/.codex/plugins/cache/egm/egm/0.1.1/agents/zoom_out.md`: Read attempted; rejected by host tool policy (`Access to path ... is denied; outside allowed directories`).
- `C:/Users/cheka/.codex/plugins/cache/egm/egm/0.1.1/resources/document_standards/zoom-out-standard.md`: Read attempted; rejected by host tool policy (`Access to path ... is denied; outside allowed directories`).
*Note on incomplete coverage*: Persona instructions and document standards located outside the active workspace could not be ingested. The review proceeded under the primary mandate specified in `review_brief.md`, applying the zoom-out structural template and code-first verification rules.

### Source Files and Existing Tests Examined
- **Composition & DI**: [`dotnet/src/Pencil2.App/Services/AppComposition.cs`](file:///D:/Projects/dotnetschool/dotnet/src/Pencil2.App/Services/AppComposition.cs), [`dotnet/src/Pencil2.App/Services/AppHostFactory.cs`](file:///D:/Projects/dotnetschool/dotnet/src/Pencil2.App/Services/AppHostFactory.cs), [`dotnet/src/Pencil2.App/Services/CorrectionStoreComposition.cs`](file:///D:/Projects/dotnetschool/dotnet/src/Pencil2.App/Services/CorrectionStoreComposition.cs), [`dotnet/src/Pencil2.App/Services/ServiceCollectionExtensions.cs`](file:///D:/Projects/dotnetschool/dotnet/src/Pencil2.App/Services/ServiceCollectionExtensions.cs).
- **Startup & Shutdown**: [`dotnet/src/Pencil2.App/App.xaml.cs`](file:///D:/Projects/dotnetschool/dotnet/src/Pencil2.App/App.xaml.cs), [`dotnet/src/Pencil2.App/Startup/StartupCoordinator.cs`](file:///D:/Projects/dotnetschool/dotnet/src/Pencil2.App/Startup/StartupCoordinator.cs), [`dotnet/src/Pencil2.App/Startup/SingleInstanceService.cs`](file:///D:/Projects/dotnetschool/dotnet/src/Pencil2.App/Startup/SingleInstanceService.cs), [`dotnet/src/Pencil2.App/Startup/ShutdownCoordinator.cs`](file:///D:/Projects/dotnetschool/dotnet/src/Pencil2.App/Startup/ShutdownCoordinator.cs), [`dotnet/src/Pencil2.App/Shell/ShellViewModel.cs`](file:///D:/Projects/dotnetschool/dotnet/src/Pencil2.App/Shell/ShellViewModel.cs).
- **Lifecycle & Storage Turnstile**: [`dotnet/src/Pencil2.Infrastructure/Data/DatabaseLifecycle.cs`](file:///D:/Projects/dotnetschool/dotnet/src/Pencil2.Infrastructure/Data/DatabaseLifecycle.cs), [`dotnet/src/Pencil2.Infrastructure/Data/GatedUnitOfWork.cs`](file:///D:/Projects/dotnetschool/dotnet/src/Pencil2.Infrastructure/Data/GatedUnitOfWork.cs), [`dotnet/src/Pencil2.Infrastructure/Data/GatedBackupService.cs`](file:///D:/Projects/dotnetschool/dotnet/src/Pencil2.Infrastructure/Data/GatedBackupService.cs), [`dotnet/src/Pencil2.Infrastructure/Data/EncryptedBackupService.cs`](file:///D:/Projects/dotnetschool/dotnet/src/Pencil2.Infrastructure/Data/EncryptedBackupService.cs), [`dotnet/src/Pencil2.Infrastructure/Data/GatedDatabaseKeySlot.cs`](file:///D:/Projects/dotnetschool/dotnet/src/Pencil2.Infrastructure/Data/GatedDatabaseKeySlot.cs), [`dotnet/src/Pencil2.Infrastructure/Data/AmbientDbScope.cs`](file:///D:/Projects/dotnetschool/dotnet/src/Pencil2.Infrastructure/Data/AmbientDbScope.cs), [`dotnet/src/Pencil2.Infrastructure/Data/Pencil2DbContextFactory.cs`](file:///D:/Projects/dotnetschool/dotnet/src/Pencil2.Infrastructure/Data/Pencil2DbContextFactory.cs), [`dotnet/src/Pencil2.Infrastructure/Data/Pencil2DbContext.cs`](file:///D:/Projects/dotnetschool/dotnet/src/Pencil2.Infrastructure/Data/Pencil2DbContext.cs).
- **Interceptors, Backstops & Backfill**: [`dotnet/src/Pencil2.Infrastructure/Data/ClosedYearBackstop.cs`](file:///D:/Projects/dotnetschool/dotnet/src/Pencil2.Infrastructure/Data/ClosedYearBackstop.cs), [`dotnet/src/Pencil2.Infrastructure/Data/StageRules/RuleRevisionPublisher.cs`](file:///D:/Projects/dotnetschool/dotnet/src/Pencil2.Infrastructure/Data/StageRules/RuleRevisionPublisher.cs), [`dotnet/src/Pencil2.Infrastructure/Data/GradeAssessmentBackfill.cs`](file:///D:/Projects/dotnetschool/dotnet/src/Pencil2.Infrastructure/Data/GradeAssessmentBackfill.cs), [`dotnet/src/Pencil2.Infrastructure/Data/AbsenceDayBackfill.cs`](file:///D:/Projects/dotnetschool/dotnet/src/Pencil2.Infrastructure/Data/AbsenceDayBackfill.cs), [`dotnet/src/Pencil2.Application/Timetable/TimetableWorkspaceSession.cs`](file:///D:/Projects/dotnetschool/dotnet/src/Pencil2.Application/Timetable/TimetableWorkspaceSession.cs).
- **Existing Unit & Lifecycle Tests**: [`dotnet/tests/Pencil2.Tests/Infrastructure/DatabaseLifecycleTests.cs`](file:///D:/Projects/dotnetschool/dotnet/tests/Pencil2.Tests/Infrastructure/DatabaseLifecycleTests.cs), [`dotnet/tests/Pencil2.Tests/Startup/ShutdownCoordinatorTests.cs`](file:///D:/Projects/dotnetschool/dotnet/tests/Pencil2.Tests/Startup/ShutdownCoordinatorTests.cs), [`dotnet/tests/Pencil2.Tests/Composition/CompositionTests.cs`](file:///D:/Projects/dotnetschool/dotnet/tests/Pencil2.Tests/Composition/CompositionTests.cs).

---

## 2. Initial Zoom Out

### Subsystem Purpose and Boundary Model
The application is a single-user desktop school management system (WPF on .NET 8) with an encrypted SQLite database. Application composition is hosted via Microsoft.Extensions.Hosting (`AppHostFactory`), registering domain, infrastructure, and presentation dependencies.

The system relies on three critical coordination invariants:
1. **Single Instance Mutual Exclusion**: `SingleInstanceService` enforces one process per user app-data path via an OS mutex and named pipes.
2. **Database Turnstile (`DatabaseLifecycle`)**: Coordinates SQLite access via an `AsyncReaderWriterLock`. Read/write application workflows acquire a shared reader token; exclusive operations (live database backup, restore, database key re-encryption) acquire an exclusive writer token to prevent database corruption and Windows file locking errors.
3. **School-Year Closure Guard (`ClosedYearBackstop`)**: An EF Core `SaveChangesInterceptor` prohibiting non-allowlisted insertions, updates, or deletions on historical school years unless explicitly sanctioned via a registered correction plan.

### Lifecycle Risk Hypotheses Formulated
- **Risk 1 (Turnstile Bypass)**: Unprotected DbContext instantiation during ViewModel queries could permit concurrent reads while exclusive database maintenance (restore/rekey) is replacing the SQLite file on disk.
- **Risk 2 (Startup Backfill vs. Save Interceptors)**: Idempotent data migration and canonical code backfills executed on startup could collide with domain backstops if historical records require normalization.
- **Risk 3 (Nested UnitOfWork & Transaction Rollback Leakage)**: Correction plans registered on the ambient DbContext might fail to rollback cleanly during transaction failures, poisoning subsequent commit validations.
- **Risk 4 (Shutdown Deadlocks or Leaks)**: Incomplete cancellation propagation during window exit or unhandled exceptions could leave background write scopes dangling.

---

## 3. Comprehension

The application lifecycle follows a strict sequence:
1. **Host Bootstrapping**: `App.OnStartup` invokes `AppHostFactory.CreateApplicationHost()`, assembling singletons (`DatabaseLifecycle`, `ShutdownCoordinator`, `SingleInstanceService`, `Pencil2DbContextFactory`) and transient page view-models.
2. **Startup Sequence**: `StartupCoordinator.OrchestrateStartupAsync` acquires single-instance ownership, runs EF Core database migrations, executes legacy backfills (`AbsenceDayBackfill.RunAsync` and `GradeAssessmentBackfill.RunAsync`), registers lookup tables, runs audit retention cleanup, and binds `ShellViewModel`.
3. **Turnstile Operations**: Shared data operations are intended to wrap inside `_databaseLifecycle.RunSharedAsync(...)`. The EF Core context factory leases new instances with dynamic encrypted SQLite connection strings from `DatabaseKeySource`.
4. **Correction Pipeline**: EF Core changes pass through `ClosedYearBackstop` and `AuditSaveChangesInterceptor`. Any mutations touching a non-current school year verify that an active `ICorrectionPlan` covers the entity type.
5. **Shutdown Sequence**: `ShutdownCoordinator.InitiateShutdownAsync` signals `CancellationTokenSource`, cancels background timers/watchers, releases the single instance mutex, terminates host services, and flushes SQLite WAL buffers.

---

## 4. Critic Findings

### Finding R1-F1: `ClosedYearBackstop` Blocks `GradeAssessmentBackfill` on Startup for Historical School Year Grades
- **Severity**: Major
- **File & Lines**:
  - [`dotnet/src/Pencil2.Infrastructure/Data/ClosedYearBackstop.cs#L298-L310`](file:///D:/Projects/dotnetschool/dotnet/src/Pencil2.Infrastructure/Data/ClosedYearBackstop.cs#L298-L310)
  - [`dotnet/src/Pencil2.Infrastructure/Data/GradeAssessmentBackfill.cs#L27-L45`](file:///D:/Projects/dotnetschool/dotnet/src/Pencil2.Infrastructure/Data/GradeAssessmentBackfill.cs#L27-L45)
  - [`dotnet/src/Pencil2.App/Startup/StartupCoordinator.cs#L236-L255`](file:///D:/Projects/dotnetschool/dotnet/src/Pencil2.App/Startup/StartupCoordinator.cs#L236-L255)
- **Quoted Evidence**:
  In [`ClosedYearBackstop.cs`](file:///D:/Projects/dotnetschool/dotnet/src/Pencil2.Infrastructure/Data/ClosedYearBackstop.cs#L298-L308):
  ```csharp
  private static readonly HashSet<Type> AllowlistedEntityTypes = new()
  {
      typeof(AuditLogEntry),
      typeof(StudentMovement)
  };
  ```
  In [`GradeAssessmentBackfill.cs`](file:///D:/Projects/dotnetschool/dotnet/src/Pencil2.Infrastructure/Data/GradeAssessmentBackfill.cs#L37-L45):
  ```csharp
  var gradesToBackfill = await db.Grades
      .Where(g => g.SubjectCode == null || g.SubjectCode == string.Empty)
      .ToListAsync(ct);
  ...
  grade.SubjectCode = subject.CanonicalCode;
  ...
  await db.SaveChangesAsync(ct);
  ```
- **Reachable Trigger & Runtime Impact**:
  When an existing SQLite database containing imported historical grades (from earlier school years where `subject_code` was unpopulated or NULL) is started, `StartupCoordinator.SeedLookupsAsync` executes `GradeAssessmentBackfill.RunAsync(db, ct)`. Because `GradeRecord` belongs to a closed school year (`record.SchoolYear != currentYear`) and is **not** included in `AllowlistedEntityTypes`, `ClosedYearBackstop.RequireCurrentYear` throws a `BusinessRuleException` with error code `NON_CURRENT_SCHOOL_YEAR`.
  `StartupCoordinator` catches the exception in a generic `catch (Exception ex)` block, logs a warning, and swallows it. Consequently, the backfill aborts prematurely on every boot, leaving historical grades with `SubjectCode == null`. Downstream reports and timetable assessments relying on canonical subject codes fail to resolve historical data. (Note: `AbsenceDayBackfill` avoids this by executing raw SQL `ExecuteSqlRawAsync`, bypassing EF Core save interceptors entirely).
- **Call Chain**:
  `App.OnStartup` $\rightarrow$ `StartupCoordinator.OrchestrateStartupAsync` $\rightarrow$ `StartupCoordinator.SeedLookupsAsync` $\rightarrow$ `GradeAssessmentBackfill.RunAsync(db, ct)` $\rightarrow$ `Pencil2DbContext.SaveChangesAsync` $\rightarrow$ `ClosedYearBackstop.SavingChangesAsync` $\rightarrow$ `ClosedYearBackstop.RequireCurrentYear` $\rightarrow$ throws `BusinessRuleException(NON_CURRENT_SCHOOL_YEAR)`.
- **Fix Direction**:
  Either:
  1. Perform the backfill using raw SQL (`UPDATE grades SET subject_code = ... WHERE ...`) matching the pattern in `AbsenceDayBackfill.cs`, or
  2. Temporarily register an internal migration correction bypass or allowlist `GradeRecord` updates during startup migration routines before user interaction begins.
- **Verification Method**:
  Create an in-memory/test SQLite database populated with `SchoolYear` 2024 (closed), set current year to 2025, insert a `GradeRecord` for 2024 with `SubjectCode = null`, and invoke `GradeAssessmentBackfill.RunAsync(db)`. Verify that `SaveChangesAsync` throws `BusinessRuleException` under the active `ClosedYearBackstop`.
- **Confidence**: High (confirmed via direct inspection of `ClosedYearBackstop` interceptor logic and `GradeAssessmentBackfill` entity modifications).
- **Counterarguments Examined**:
  *Could `db.GradeTeacherCorrectionPlans` cover this?* No; `GradeAssessmentBackfill` runs during startup initialization before any UI session or correction plan scope is instantiated. `db.CorrectionPlans` is empty.

---

### Finding R1-F2: `RuleRevisionPublisher.InTransactionAsync` Omits `FetMappingCorrectionPlan` from Rollback State Snapshot
- **Severity**: Major
- **File & Lines**:
  - [`dotnet/src/Pencil2.Infrastructure/Data/StageRules/RuleRevisionPublisher.cs#L19-L26`](file:///D:/Projects/dotnetschool/dotnet/src/Pencil2.Infrastructure/Data/StageRules/RuleRevisionPublisher.cs#L19-L26)
  - [`dotnet/src/Pencil2.Infrastructure/Data/StageRules/RuleRevisionPublisher.cs#L80-L95`](file:///D:/Projects/dotnetschool/dotnet/src/Pencil2.Infrastructure/Data/StageRules/RuleRevisionPublisher.cs#L80-L95)
  - [`dotnet/src/Pencil2.Infrastructure/Data/Pencil2DbContext.cs#L104-L122`](file:///D:/Projects/dotnetschool/dotnet/src/Pencil2.Infrastructure/Data/Pencil2DbContext.cs#L104-L122)
- **Quoted Evidence**:
  In [`Pencil2DbContext.cs`](file:///D:/Projects/dotnetschool/dotnet/src/Pencil2.Infrastructure/Data/Pencil2DbContext.cs#L104-L115):
  ```csharp
  internal List<ICorrectionPlan> CorrectionPlans { get; } = new();
  ...
  public IReadOnlyList<FetMappingCorrectionPlan> FetMappingCorrectionPlans =>
      PlanSublist<FetMappingCorrectionPlan>();
  ```
  In [`RuleRevisionPublisher.cs`](file:///D:/Projects/dotnetschool/dotnet/src/Pencil2.Infrastructure/Data/StageRules/RuleRevisionPublisher.cs#L19-L26):
  ```csharp
  var studentMovementPlans = db.StudentMovementCorrectionPlans.ToList();
  var studentFilePlans = db.StudentFileCorrectionPlans.ToList();
  var gradeTeacherPlans = db.GradeTeacherCorrectionPlans.ToList();
  var assignmentPlans = db.AssignmentCorrectionPlans.ToList();
  var affiliationPlans = db.AffiliationCorrectionPlans.ToList();
  var profilePlans = db.ProfileCorrectionPlans.ToList();
  // FetMappingCorrectionPlans is NOT captured!
  ```
- **Reachable Trigger & Runtime Impact**:
  In uncommitted changes, `Pencil2DbContext` unified all correction plan sublists under `internal List<ICorrectionPlan> CorrectionPlans`. However, `RuleRevisionPublisher.InTransactionAsync` snapshots existing correction plans before starting a stage-rule revision transaction, and in its `finally` block cleanses any newly registered plans that were added during the failed attempt.
  Because `FetMappingCorrectionPlans` was omitted from the snapshot and rollback cleanup in lines 80–95:
  If a timetable stage rule revision fails while an `EfFetMappingCorrectionPlanScope` is active within `InTransactionAsync`, the newly appended `FetMappingCorrectionPlan` remains lingering in `db.CorrectionPlans`. When subsequent operations call `db.RequireValidCorrections()` prior to commit, EF Core validates that all plans in `db.CorrectionPlans` have been formally committed. The lingering aborted plan fails `plan.RequireFinalCommit()`, throwing an `InvalidOperationException` that corrupts the DbContext session and aborts all subsequent valid commits.
- **Call Chain**:
  `RuleRevisionPublisher.InTransactionAsync` $\rightarrow$ failure during action $\rightarrow$ `finally` executes $\rightarrow$ restores 6 plan types but omits `FetMappingCorrectionPlan` $\rightarrow$ `Pencil2DbContext.CorrectionPlans` retains dirty plan $\rightarrow$ next `Pencil2DbContext.RequireValidCorrections()` $\rightarrow$ `fetPlan.RequireFinalCommit()` fails $\rightarrow$ throws `InvalidOperationException`.
- **Fix Direction**:
  Instead of manually listing and restoring individual concrete plan types, `RuleRevisionPublisher` should snapshot `db.CorrectionPlans.ToList()` and restore `db.CorrectionPlans` directly, or explicitly add `db.FetMappingCorrectionPlans` to the snapshot and restore sets.
- **Verification Method**:
  Run a test that registers a `FetMappingCorrectionPlan`, triggers a fault inside `RuleRevisionPublisher.InTransactionAsync`, and checks whether `db.FetMappingCorrectionPlans` or `db.CorrectionPlans` contains the orphaned plan.
- **Confidence**: High (uncommitted structural discrepancy directly observed between `Pencil2DbContext` plan collections and `RuleRevisionPublisher` rollback snapshot).
- **Counterarguments Examined**:
  *Does `InTransactionAsync` only handle timetable rules?* Yes, and timetable rules are precisely the domain where `FetMappingCorrectionPlan` is utilized for mapping external FET timetable entries.

---

### Finding R1-F3: Direct Read Queries in Active ViewModels Bypass `DatabaseLifecycle` Turnstile Gate
- **Severity**: Major
- **File & Lines**:
  - [`dotnet/src/Pencil2.Infrastructure/Data/DatabaseLifecycle.cs#L85-L105`](file:///D:/Projects/dotnetschool/dotnet/src/Pencil2.Infrastructure/Data/DatabaseLifecycle.cs#L85-L105)
  - [`dotnet/src/Pencil2.App/Services/AppHostFactory.cs#L155-L158`](file:///D:/Projects/dotnetschool/dotnet/src/Pencil2.App/Services/AppHostFactory.cs#L155-L158)
  - [`dotnet/src/Pencil2.Infrastructure/Data/AmbientDbScope.cs#L30-L36`](file:///D:/Projects/dotnetschool/dotnet/src/Pencil2.Infrastructure/Data/AmbientDbScope.cs#L30-L36)
  - [`dotnet/src/Pencil2.App/Shell/ShellViewModel.cs#L521-L545`](file:///D:/Projects/dotnetschool/dotnet/src/Pencil2.App/Shell/ShellViewModel.cs#L521-L545)
- **Quoted Evidence**:
  In [`DatabaseLifecycle.cs`](file:///D:/Projects/dotnetschool/dotnet/src/Pencil2.Infrastructure/Data/DatabaseLifecycle.cs#L97-L105):
  ```csharp
  // RunSharedAsync acquires the shared reader lock to allow concurrent reads/writes
  // while blocking exclusive operations (backup restore, rekeying).
  await _lock.WaitAsync(ct);
  ```
  In [`ShellViewModel.cs`](file:///D:/Projects/dotnetschool/dotnet/src/Pencil2.App/Shell/ShellViewModel.cs#L526-L536):
  ```csharp
  await _databaseLifecycle.RunExclusiveAsync(async ct =>
  {
      await _backupService.RestoreBackupAsync(tempFile, password, ct);
  });
  ```
  In [`StudentsListViewModel.cs`](file:///D:/Projects/dotnetschool/dotnet/src/Pencil2.App/Students/StudentsListViewModel.cs#L112-L115) (and Absences / Timetable view models):
  ```csharp
  using var scope = _dbScope.Lease();
  var students = await scope.DbContext.Students
      .Where(...)
      .ToListAsync(ct);
  ```
- **Reachable Trigger & Runtime Impact**:
  The system's architectural invariant mandates that all database operations pass through `DatabaseLifecycle` so that exclusive operations (`RestoreBackupAsync`, `CreateBackupAsync`, password rekeying) do not execute concurrently with database queries.
  However, while `Page.ActivateAsync` wraps the initial page load in `RunSharedAsync` and `GatedUnitOfWork` wraps write transactions, ongoing user-driven queries on active pages (such as paging/searching students, searching staff attendance, or filtering absences) call `_dbScope.Lease()` without acquiring `DatabaseLifecycle.RunSharedAsync`.
  When a user initiates a database restore (`ShellViewModel.RestoreDatabaseCommand`), `RunExclusiveAsync` acquires the exclusive turnstile lock, but ungated read queries initiated from background UI search debounces or filter changes proceed concurrently. On Windows, SQLite holds file locks on the database and WAL sidecars. When `RestoreBackupAsync` attempts `File.Move(tempPath, _dbPath, overwrite: true)` or deletes sidecar files while an ungated DbContext has an open connection, Windows immediately raises an `IOException` (`The process cannot access the file because it is being used by another process`), aborting restore and leaving the database in an inconsistent state.
- **Call Chain**:
  User clicks "Restore Backup" $\rightarrow$ `ShellViewModel` enters `DatabaseLifecycle.RunExclusiveAsync` $\rightarrow$ Background debounce triggers `StudentsListViewModel.SearchAsync` $\rightarrow$ `AmbientDbScope.Lease()` $\rightarrow$ EF Core executes SQLite query $\rightarrow$ `EncryptedBackupService.RestoreBackupAsync` executes `File.Move` $\rightarrow$ Windows file lock violation $\rightarrow$ throws `IOException`.
- **Fix Direction**:
  Enforce the turnstile at the context leasing boundary: integrate `DatabaseLifecycle.RunSharedAsync` directly into `AmbientDbScope.LeaseAsync()` or `Pencil2DbContextFactory.CreateDbContext()`, ensuring that no `DbContext` connection can be opened while an exclusive maintenance lock is held.
- **Verification Method**:
  Construct a test where an active thread continuously executes queries via `_dbScope.Lease()` while a background task invokes `DatabaseLifecycle.RunExclusiveAsync` to replace or move the database file. Verify that file lock contention occurs if the queries do not acquire the shared turnstile lock.
- **Confidence**: High (verified call graphs of ViewModels vs. `DatabaseLifecycle` usage in `AppHostFactory` and `ShellViewModel`).
- **Counterarguments Examined**:
  *Does SQLite WAL mode prevent sharing violations?* WAL mode permits concurrent readers and writers, but Windows OS file locks still block file system operations (`File.Move`, `File.Delete`, truncation) when handles are open.

---

### Finding R1-F4: Duplicate Registration of `AddCorrectionStores()` in `AppHostFactory`
- **Severity**: Nit
- **File & Lines**:
  - [`dotnet/src/Pencil2.App/Services/AppHostFactory.cs#L159-L160`](file:///D:/Projects/dotnetschool/dotnet/src/Pencil2.App/Services/AppHostFactory.cs#L159-L160)
  - [`dotnet/src/Pencil2.App/Services/AppComposition.cs#L225`](file:///D:/Projects/dotnetschool/dotnet/src/Pencil2.App/Services/AppComposition.cs#L225)
  - [`dotnet/src/Pencil2.App/Services/CorrectionStoreComposition.cs#L17-L29`](file:///D:/Projects/dotnetschool/dotnet/src/Pencil2.App/Services/CorrectionStoreComposition.cs#L17-L29)
- **Quoted Evidence**:
  In [`AppComposition.cs`](file:///D:/Projects/dotnetschool/dotnet/src/Pencil2.App/Services/AppComposition.cs#L224-L225):
  ```csharp
  services.AddPencil2Data();
  services.AddCorrectionStores();
  ```
  In [`AppHostFactory.cs`](file:///D:/Projects/dotnetschool/dotnet/src/Pencil2.App/Services/AppHostFactory.cs#L158-L160):
  ```csharp
  services.AddPencil2Application();
  services.AddCorrectionStores();
  ```
- **Reachable Trigger & Runtime Impact**:
  In the uncommitted changes consolidating correction stores, `AddCorrectionStores()` was added to `AppComposition.AddPencil2Application()`. However, `AppHostFactory.ConfigureServices` also retained its explicit invocation of `services.AddCorrectionStores()`.
  While DI resolution for transients remains functional, registering store implementations, correction validators, and view models (`StudentMovementsViewModel`) twice causes duplicate registrations in `IServiceCollection`. If any consumer resolves `IEnumerable<ICorrectionStore>`, duplicate entries are returned, causing redundant processing loops during store enumeration.
- **Call Chain**:
  `AppHostFactory.CreateApplicationHost` $\rightarrow$ calls `services.AddPencil2Application()` (invoking `services.AddCorrectionStores()`) $\rightarrow$ immediately calls `services.AddCorrectionStores()` again.
- **Fix Direction**:
  Remove the redundant `services.AddCorrectionStores();` call from `AppHostFactory.cs` line 160.
- **Verification Method**:
  Inspect `host.Services.GetServices<StudentMovementsViewModel>()` or inspect service descriptors on startup to observe duplicate registrations.
- **Confidence**: High (plain textual duplication in uncommitted composition root).
- **Counterarguments Examined**:
  *Does `TryAdd` protect against this?* `AddCorrectionStores` uses `services.AddTransient<...>`, not `TryAddTransient`, so duplicate descriptors are appended to the service collection.

---

### Finding R1-F5: Ungated Fire-and-Forget Database Query in `TimetableWorkspaceSession.NotifyExternalModification`
- **Severity**: Nit
- **File & Lines**:
  - [`dotnet/src/Pencil2.Application/Timetable/TimetableWorkspaceSession.cs#L164-L167`](file:///D:/Projects/dotnetschool/dotnet/src/Pencil2.Application/Timetable/TimetableWorkspaceSession.cs#L164-L167)
- **Quoted Evidence**:
  In [`TimetableWorkspaceSession.cs`](file:///D:/Projects/dotnetschool/dotnet/src/Pencil2.Application/Timetable/TimetableWorkspaceSession.cs#L164-L167):
  ```csharp
  public void NotifyExternalModification(string schoolYear, string cycleCode)
  {
      _ = NotifyExternalModificationAsync(schoolYear, cycleCode);
  }
  ```
- **Reachable Trigger & Runtime Impact**:
  `NotifyExternalModification` is a synchronous void method invoked when external timetable file changes are detected. It discards the returned `Task` (`_ = NotifyExternalModificationAsync(...)`) without passing or linking to any application shutdown `CancellationToken` or acquiring `DatabaseLifecycle.RunSharedAsync`.
  If the application is closing or entering an exclusive backup/restore cycle when an external file watcher triggers this callback, the discarded task spins up on the thread pool, creating an ungated query against `_dataStore.ListByYearAsync(schoolYear, ct)` that races shutdown disposal and exclusive database locks.
- **Call Chain**:
  File watcher triggers `TimetableWorkspaceSession.NotifyExternalModification` $\rightarrow$ fire-and-forget `NotifyExternalModificationAsync` $\rightarrow$ background query executed during shutdown or exclusive lock.
- **Fix Direction**:
  Accept a `CancellationToken` linked to `ShutdownCoordinator.ShutdownToken`, wrap the internal read in `_databaseLifecycle.RunSharedAsync`, and properly track or await the task rather than discarding it.
- **Verification Method**:
  Trigger `NotifyExternalModification` immediately before invoking `ShutdownCoordinator.InitiateShutdownAsync()` and observe background task running after host disposal.
- **Confidence**: High (code inspection confirms unobserved discarded Task).
- **Counterarguments Examined**:
  *Is this mitigated by file watcher debouncing?* Debouncing reduces frequency but does not provide lifecycle synchronization or cancellation guarantees.

---

## 5. Intermediate Zoom Out

### Evaluation of Initial Hypotheses Against Evidence
The investigation confirmed several of the initial lifecycle concerns while disproving others:
- **Confirmed**: The turnstile locking mechanism (`DatabaseLifecycle`) is robustly implemented in theory, but its practical application is incomplete. While page activation and transactional writes are gated, general ViewModel query leases bypass the gate entirely (Finding R1-F3). Furthermore, startup backfills clash directly with EF Core interceptor backstops (Finding R1-F1).
- **Disproved / Non-Issue: Captive Dependency Leak in DI**:
  *Hypothesis*: Transient ViewModels might be capturing scoped DbContext instances inside singleton coordinators.
  *Finding*: Verified safe. `AppComposition.cs` registers `Pencil2DbContextFactory` and `AmbientDbScope` as singletons, and ViewModels correctly lease short-lived DbContext instances via `using var scope = _dbScope.Lease()`. No captive DbContext instances were found in singleton coordinators.
- **Disproved / Non-Issue: Unencrypted Backup False Alarm**:
  *Hypothesis*: Temporary backup files created during backup export could linger unencrypted on disk.
  *Finding*: Verified safe. `EncryptedBackupService.cs` writes directly to AES-GCM encrypted streams and enforces `File.Delete` in `finally` blocks for temporary staging files.

---

## 6. Release Readiness

### Supported Findings Summary
The current composition and lifecycle architecture is well-structured in its primary components, but contains reachable edge-case defects that should be addressed before release:
1. **R1-F1**: Startup failure on legacy databases with un-backfilled historical grades due to `ClosedYearBackstop` enforcement.
2. **R1-F2**: Uncommitted correction plan unification in `Pencil2DbContext` leaves `FetMappingCorrectionPlans` unhandled during `RuleRevisionPublisher` transaction rollbacks, leading to session corruption.
3. **R1-F3**: Ungated ViewModel read queries can collide with exclusive database maintenance (restore/rekey), precipitating Windows file sharing violations.
4. **R1-F4**: Redundant `AddCorrectionStores()` call in `AppHostFactory`.
5. **R1-F5**: Fire-and-forget async execution in `TimetableWorkspaceSession.NotifyExternalModification`.

### Verification Gaps & Recommendations
- **Gaps**: Full end-to-end restore under active UI load could not be dynamically executed due to strict read-only review constraints.
- **Recommended Action**:
  - Apply the SQL update pattern in `GradeAssessmentBackfill` matching `AbsenceDayBackfill`.
  - Update `RuleRevisionPublisher` to snapshot the unified `CorrectionPlans` collection.
  - Wire `DatabaseLifecycle.RunSharedAsync` into `AmbientDbScope.Lease` or context creation.
  - Remove the duplicate DI registration in `AppHostFactory.cs`.
