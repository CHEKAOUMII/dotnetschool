# Provider execution caveat

Requested model: `gemini-3.8-flash-high`, provider `claudeAgent`.
Reported executed model: `gemini-3.8-flash-n`.
This returned report does not establish that the requested model was used. The parent has not validated the findings. The original reviewer text follows unchanged.

---

# Architecture Codebase Review Report: Stage 5 Initial Zoom Out

**Reviewer Persona:** Skeptical Architect (`egm-zoom-out` / Zoom Out Goldfish)  
**Standard Applied:** Zoom Out Standard (`resources/document_standards/zoom-out-standard.md`)  
**Scope Document:** `docs/reviews/egm-codebase-2026-11-12/review_scope.md`  
**Working Tree Baseline Commit:** `04e52747c4abf74624650fcf258137bdd4b578c6`  
**Review Execution Date:** 2026-11-12  
**Test Run Status:** **Explicitly No Tests Were Run.** This is a strictly read-only architectural evaluation based on source inspection, structural dependency analysis, and test source reads.

---

## 1. Scope, Exact Paths Read, and Limitations

### 1.1 Confirmation of Mandatory Reads
Every mandatory entry point, standard, and agent instruction specified was read in full prior to reviewing source code:
1. **Assigned Persona:** `C:\Users\cheka\.codex\plugins\cache\egm\egm\0.1.1\agents\zoom_out.md`
2. **Quality Standard:** `C:\Users\cheka\.codex\plugins\cache\egm\egm\0.1.1\resources\document_standards\zoom-out-standard.md`
3. **Review Scope:** `docs/reviews/egm-codebase-2026-11-12/review_scope.md`
4. **Mandatory Repository Entry Points (13 files):**
   - Root Overview: `README.md`
   - Domain Instructions: `docs/agents/domain.md`
   - Domain Glossary: `GLOSSARY.md`
   - Import Boundary Decision: `docs/adr/0001-import-boundary-and-raw-row-provenance.md`
   - Import Lifecycle Proposal: `docs/adr/0002-import-attempt-lifecycle-and-raw-retention.md`
   - .NET Solution Overview: `dotnet/README.md`
   - Source Architecture: `dotnet/src/README.md`
   - Domain Layer Architecture: `dotnet/src/Pencil2.Domain/README.md`
   - Application Layer Architecture: `dotnet/src/Pencil2.Application/README.md`
   - Infrastructure Layer Architecture: `dotnet/src/Pencil2.Infrastructure/README.md`
   - Desktop Application Architecture: `dotnet/src/Pencil2.App/README.md`
   - UI Library Architecture: `dotnet/src/Pencil2.UI/README.md`
   - Triage Labels: `docs/agents/triage-labels.md`
5. **Agent Governance Instructions:**
   - Root Instructions: `AGENTS.md`
   - Issue Tracker Protocols: `docs/agents/issue-tracker.md`

### 1.2 Production Source and Test Paths Inspected
- **Project Structure & Layer Boundaries:**
  - `dotnet/src/Pencil2.Domain/Pencil2.Domain.csproj`
  - `dotnet/src/Pencil2.Application/Pencil2.Application.csproj`
  - `dotnet/src/Pencil2.Infrastructure/Pencil2.Infrastructure.csproj`
  - `dotnet/src/Pencil2.UI/Pencil2.UI.csproj`
  - `dotnet/src/Pencil2.App/Pencil2.App.csproj`
- **Application Composition, Lifecycle & Concurrency Gating:**
  - `dotnet/src/Pencil2.App/App.xaml.cs`
  - `dotnet/src/Pencil2.App/Services/AppComposition.cs`
  - `dotnet/src/Pencil2.App/Services/AppHostFactory.cs`
  - `dotnet/src/Pencil2.App/Services/DatabaseLifecycle.cs`
  - `dotnet/src/Pencil2.App/Services/GatedUnitOfWork.cs`
  - `dotnet/src/Pencil2.App/Services/UnavailablePort.cs`
  - `dotnet/src/Pencil2.App/Services/ModuleAvailability.cs`
  - `dotnet/src/Pencil2.App/Shell/ShellViewModel.cs`
- **Application Security Guards & Persistence Interception:**
  - `dotnet/src/Pencil2.Application/Auth/AcademicWriteGuard.cs`
  - `dotnet/src/Pencil2.Application/Auth/CorrectionExecution.cs`
  - `dotnet/src/Pencil2.Infrastructure/Data/ClosedYearBackstop.cs`
  - `dotnet/src/Pencil2.Infrastructure/Data/Pencil2DbContext.cs`
  - `dotnet/src/Pencil2.Infrastructure/Data/AmbientDbScope.cs`
  - `dotnet/src/Pencil2.Infrastructure/Data/ServiceCollectionExtensions.cs`
  - `dotnet/src/Pencil2.Infrastructure/Data/ProfileCorrectionPlan.cs`
  - `dotnet/src/Pencil2.Infrastructure/Repositories/EfStudentRepository.cs`
- **Import Pipeline Orchestration & Domain Boundaries:**
  - `dotnet/src/Pencil2.Application/ImportCenter/ImportPipeline.cs`
  - `dotnet/src/Pencil2.Application/ImportCenter/ImportNormalizer.cs`
  - `dotnet/src/Pencil2.Domain/Importing/ImportBatch.cs`
  - `dotnet/src/Pencil2.Domain/Lookups/LookupCatalogs.cs`
  - `dotnet/src/Pencil2.Domain/Lookups/LookupNormalizer.cs`
  - `dotnet/src/Pencil2.Application/ImportCenter/Fet/FetTeacherResolver.cs`
- **Representative Feature Paths & Uncommitted Changes:**
  - `dotnet/src/Pencil2.App/Dashboard/StudentDashboardQuery.cs`
  - `dotnet/src/Pencil2.App/Dashboard/JourneyModels.cs`
  - `dotnet/src/Pencil2.App/Dashboard/DashboardViewModel.cs`
  - `dotnet/src/Pencil2.App/Dashboard/Views/DashboardView.xaml`
  - `dotnet/src/Pencil2.UI/Themes/Tokens.xaml`
  - `dotnet/src/Pencil2.UI/Controls/README.md`
  - `dotnet/src/Pencil2.App/Exams/ExamsScheduleViewModel.cs`
  - `dotnet/src/Pencil2.App/Students/StudentsListViewModel.cs`
- **Test Corroboration:**
  - `dotnet/tests/Pencil2.App.Tests/DashboardTests.cs`

### 1.3 Inaccessible Inputs & Limitations
- **Inaccessible Inputs:** None. All repository files, standards, and referenced targets were fully accessible.
- **Scope Limitations:** Review is non-executing. Compilation, build validation, automated tests, runtime application tracing, database operations, and external network requests were strictly omitted per instructions.

---

## 2. Architectural Findings

### Finding ZO-01: Gated Database Turnstile Leakage — Direct Repository Reads and ViewModel Query Flows Bypass DatabaseLifecycle Gate

- **Stable ID:** `ZO-01`
- **Severity:** Major
- **Category:** Confirmed Defect
- **Affected Scope:** 
  - `dotnet/src/Pencil2.App/Services/AppHostFactory.cs:156-161`
  - `dotnet/src/Pencil2.App/Services/AppComposition.cs:159-161`
  - `dotnet/src/Pencil2.Infrastructure/Data/AmbientDbScope.cs:31-37`
  - `dotnet/src/Pencil2.App/Dashboard/DashboardViewModel.cs:511-513`
  - `dotnet/src/Pencil2.App/Students/StudentsListViewModel.cs:385-392`
- **Triggering Workflow:**
  An exclusive database maintenance operation (such as the automated exit backup in `App.OnExit`, on-demand online backup in `EncryptedBackupService`, or database restore via `GatedBackupService.RestoreAsync` taking `DatabaseLifecycle.EnterExclusiveAsync`) executes while an active user-driven or background read query is running (such as home dashboard refresh, student search/pagination, or background report generation).
- **Consequence:**
  The system's core global concurrency invariant—stated in `README.md:15` as *"Database access is gated through an asynchronous writer-preferring concurrency turnstile (DatabaseLifecycle), guaranteeing that shared transactions yield during exclusive operations (database backup, restore, and rekeying)"*—is invalidated. Because queries do not take the shared turnstile, the exclusive gate observes `_readers == 0` and immediately executes exclusive backup/restore operations concurrently with active SQLite reads. In the case of database restoration (swapping the underlying SQLite file on disk and closing connections), in-flight queries crash with disk I/O errors or read corrupted database pages.
- **Supporting Code Evidence:**
  1. `DatabaseLifecycle.cs:27-32` is designed as a process-wide writer-preferring reader/writer lock requiring all shared work to take `EnterSharedAsync` or `RunSharedAsync`.
  2. In `AppHostFactory.cs:159-161`, the `DatabaseLifecycle` turnstile is applied **only** as a decorator around `IUnitOfWork` (`services.AddTransient<IUnitOfWork>(provider => new GatedUnitOfWork(..., provider.GetRequiredService<DatabaseLifecycle>()))`).
  3. All read queries in repositories (e.g. `EfStudentRepository.ListByYearAsync`, `EfStudentRepository.ListPagedAsync`) execute directly through `AmbientDbScope.Lease()` (`AmbientDbScope.cs:31-37`), which calls `_factory.CreateDbContext()` when outside an active unit of work. `AmbientDbScope` and `Pencil2DbContextFactory` reside in `Pencil2.Infrastructure` and have zero awareness or wiring of `DatabaseLifecycle`.
  4. While `ShellViewModel.cs:534-535` wraps page navigation activation (`ActivateAsync`) in `_databaseLifecycle.RunSharedAsync`, any subsequent user interaction within pages—such as `DashboardViewModel.RefreshAsync` (`DashboardViewModel.cs:511`), `StudentsListViewModel.LoadAsync` (`StudentsListViewModel.cs:385`), or debounced search queries—executes via `Task.Run` without acquiring `DatabaseLifecycle.RunSharedAsync`.
- **Bounded Proposed Next Action:**
  Promote the turnstile gate contract into `Pencil2.Infrastructure` (or inject an `IDatabaseGate` interface into `Pencil2DbContextFactory` and `AmbientDbScope`), ensuring that any `DbContextLease` created outside a unit of work acquires a shared lease on the turnstile and releases it upon disposal.
- **Strongest Counterargument / Cost:**
  Enforcing turnstile acquisition inside `AmbientDbScope.Lease()` or `DbContextFactory` adds synchronization overhead to every short-lived context instantiation across all threads, and requires careful lease tracking to prevent self-deadlocks if an exclusive operation attempts to execute on an async context that indirectly holds an unreleased read lease.

---

### Finding ZO-02: Monolithic Coupling and Abstraction Explosion in Historical Academic Write Guards and SaveChanges Backstop

- **Stable ID:** `ZO-02`
- **Severity:** Major
- **Category:** Architectural Advice
- **Affected Scope:**
  - `dotnet/src/Pencil2.Application/Auth/AcademicWriteGuard.cs:49-68, 263-506`
  - `dotnet/src/Pencil2.Infrastructure/Data/ClosedYearBackstop.cs:86-103, 169-270`
  - `dotnet/src/Pencil2.Infrastructure/Data/Pencil2DbContext.cs:24-32`
- **Triggering Workflow:**
  Extending or maintaining historical correction capabilities for domain entities (e.g., student movements, grades, student files, profiles, timetable mappings, teacher affiliations, or stage rules).
- **Consequence:**
  Extreme violation of the Open-Closed Principle and clean layer separation. `AcademicWriteIntent` has degraded into an 18-parameter God-Object parameter bag. Both the application service guard (`AcademicWriteGuard`) and the persistence backstop (`ClosedYearBackstop`) maintain sprawling 12-branch `if-else` dispatch tables that must be simultaneously updated whenever historical corrections are added. `ClosedYearBackstop` in the persistence layer directly couples to 12 separate concrete `*CorrectionPlan` classes in `Pencil2.Infrastructure.Data`, and `Pencil2DbContext` is cluttered with 7 custom `PlanSublist<T>` wrapper properties.
- **Supporting Code Evidence:**
  1. `AcademicWriteIntent` (`AcademicWriteGuard.cs:49-68`) bundles disparate entity identities into one monolithic type (`StudentId`, `TeacherId`, `GradeId`, `MovementId`, `AssignmentId`, `DocumentKey`, `ProfileTabKey`, `RuleCorrection`, `TargetDigest`, etc.).
  2. `AcademicWriteGuard.EvaluateYear` (`AcademicWriteGuard.cs:266-506`) contains 240 lines of repetitive conditional logic verifying each specific correction operation string against `ConfirmedCorrection.Current`.
  3. `ClosedYearBackstop.ThrowIfBlocked` and `IsConfirmedEffect` (`ClosedYearBackstop.cs:86-103, 169-270`) duplicate these exact operation string checks at the EF Core `SaveChanges` interception boundary, directly calling concrete plans (`RuleCorrectionPlan`, `RulePackageCorrectionPlan`, `TeacherCorrectionEffects`, `GradeCorrectionPlan`, `GradeTeacherCorrectionPlan`, `StudentMovementCorrectionPlan`, `AbsenceCorrectionPlan`, `StudentFileCorrectionPlan`, `ProfileCorrectionPlan`, `AffiliationCorrectionPlan`, `AssignmentCorrectionPlan`, `FetMappingCorrectionPlan`).
  4. `Pencil2DbContext.cs:24-32` exposes internal `PlanSublist<T>` properties on the core `DbContext` to manage state for each individual correction plan.
- **Bounded Proposed Next Action:**
  Replace the centralized 240-line dispatch cascade with a modular, polymorphic validation contract (e.g., `IHistoricalCorrectionRule` or `ICorrectionEffectValidator`) registered in DI per domain feature. Have `AcademicWriteGuard` and `ClosedYearBackstop` resolve the matching validator by `operation.Name`, decoupling the core guards and `Pencil2DbContext` from feature-specific entity keys and plans.
- **Strongest Counterargument / Cost:**
  The current hardcoded allowlist was built intentionally as defensive hardening to guarantee that historical year modifications fail closed unless explicitly enumerated in code. Replacing it with a dynamic or polymorphic registry could slightly increase the risk of accidental bypass if a validator registration is misconfigured.

---

### Finding ZO-03: Layer Boundary Inversion and Duplicated Reference Data Resolution in StudentDashboardQuery

- **Stable ID:** `ZO-03`
- **Severity:** Major
- **Category:** Architectural Advice
- **Affected Scope:**
  - `dotnet/src/Pencil2.App/Dashboard/StudentDashboardQuery.cs:16-25, 51-74, 118-127, 301-346`
  - `dotnet/src/Pencil2.App/Dashboard/JourneyModels.cs:100-104`
- **Triggering Workflow:**
  Loading and refreshing the home page / executive dashboard, displaying educational level breakdowns, and calculating subject student-to-teacher ratios.
- **Consequence:**
  Boundary inversion and business logic leakage into the WPF desktop project (`Pencil2.App`). The dashboard query directly performs complex domain aggregation, JSON document decoding (`TimetableDocumentCodec`), in-memory student-to-section joining, and ad-hoc teacher key hashing in the presentation layer. Furthermore, it duplicates Moroccan educational level names via a hardcoded switch statement, ignoring canonical reference data in `Pencil2.Domain.Lookups.EducationLevel`, and performs non-canonical lowercase teacher string matching that bypasses existing normalizers (`LookupNormalizer` and `FetTeacherResolver`).
- **Supporting Code Evidence:**
  1. `IDashboardQuery` and its implementation `StudentDashboardQuery` reside in `Pencil2.App.Dashboard` rather than `Pencil2.Application` or `Pencil2.Infrastructure`.
  2. `StudentDashboardQuery.cs:118-127` hardcodes a switch statement translating level codes to Arabic labels (`"1" => "الأولى ثانوي إعدادي"`, `"TC" => "الجذع المشترك"`, `"1BAC" => "الأولى بكالوريا"`, etc.) instead of reading from `EducationLevel` (`dotnet/src/Pencil2.Domain/Lookups/LookupCatalogs.cs:40-66`) or `ISectionLevelProvider`.
  3. `StudentDashboardQuery.cs:16-25` hardcodes Moroccan curriculum subject names (`ExcludedSubjects`) in the WPF presentation layer rather than in domain lookup catalog policies.
  4. `StudentDashboardQuery.cs:330-346` implements an ad-hoc `ResolveCanonicalTeacherKey` using `name.Trim().ToLowerInvariant()` without diacritic stripping, wasla folding, or definite article normalization, which diverges from `LookupNormalizer.Normalize` (`LookupNormalizer.cs:41-95`) and `TeacherNameKey.NormalizeIdentityKey` used across the rest of the application.
- **Bounded Proposed Next Action:**
  Move `IDashboardQuery` into `Pencil2.Application.Dashboard` and `StudentDashboardQuery` into `Pencil2.Infrastructure` (or `Pencil2.Application`), refactoring it to consume `EducationLevel` from the database/catalog and to use canonical teacher normalization helpers.
- **Strongest Counterargument / Cost:**
  `StudentDashboardQuery` was authored as a presentation-specific view adapter to aggregate disparate data shapes for the "Student Journey" bento cards. Moving it into Application requires introducing specialized query DTOs into the Application layer for a single dashboard view.

---

### Finding ZO-04: Reinventing Existing Infrastructure — DashboardView Hand-Rolls Bar Geometry Instead of Utilizing Pencil2.UI Chart Controls

- **Stable ID:** `ZO-04`
- **Severity:** Nit
- **Category:** Architectural Advice
- **Affected Scope:**
  - `dotnet/src/Pencil2.App/Dashboard/DashboardViewModel.cs:69-70, 908-925, 949-953, 1042-1043`
  - `dotnet/src/Pencil2.App/Dashboard/Views/DashboardView.xaml:24-34`
- **Triggering Workflow:**
  Rendering and styling the two-series age distribution and subject ratio bar charts on the home dashboard.
- **Consequence:**
  Reinventing the wheel and failing to leverage design system components. `Pencil2.UI.Controls` already includes vector-rendered, theme-aware, RTL-tested chart controls (`GroupedBarChart` and `BarChart` in `Charts.cs`). Instead of using them, `DashboardViewModel` calculates device-independent pixel heights manually (`MaxBarHeight = 142`, `Height(...)`), and `DashboardView.xaml` hand-rolls custom bar columns using nested WPF `Border` controls inside a `StackPanel`.
- **Supporting Code Evidence:**
  1. `Pencil2.UI.Controls.Charts.cs` (documented in `dotnet/src/Pencil2.UI/Controls/README.md:10-13`) provides `GroupedBarChart` with `Labels`, `Series`, `MaxValue`, theme-aware `ChartPalette` brushes, and DPI scaling (actively used in `dotnet/src/Pencil2.App/Staff/Views/PerformanceView.xaml`).
  2. `DashboardViewModel.cs:69-70` defines manual geometry constants `MaxBarHeight = 142` and `MinVisibleBarHeight = 8`, and performs explicit pixel math in `Height(int value, double max)` (`DashboardViewModel.cs:1042-1043`).
  3. `DashboardView.xaml:24-34` manually creates bar columns via:
     ```xml
     <Border Width="14" VerticalAlignment="Bottom" Height="{Binding FirstHeight}" ... />
     <Border Width="14" VerticalAlignment="Bottom" Height="{Binding SecondHeight}" ... />
     ```
- **Bounded Proposed Next Action:**
  Adopt `Pencil2.UI.Controls.GroupedBarChart` or `BarChart` for the dashboard visualizations, removing pixel-height calculations and geometry constants from `DashboardViewModel`.
- **Strongest Counterargument / Cost:**
  `DashboardView.xaml` attaches specific interactive features to individual bar columns (such as separate tooltips for males vs. females, click-to-select commands for age buckets, and an "over-age vigilance" highlight trigger) that `GroupedBarChart`'s canvas-drawing implementation does not currently expose as individual templated visual elements.

---

## 3. Summary of Findings

| ID | Title | Severity | Category | Primary Affected Files |
|---|---|---|---|---|
| **ZO-01** | Gated Database Turnstile Leakage — Direct Repository Reads Bypass Lifecycle Gate | Major | Confirmed Defect | `AppComposition.cs`, `AppHostFactory.cs`, `AmbientDbScope.cs`, `DashboardViewModel.cs`, `StudentsListViewModel.cs` |
| **ZO-02** | Monolithic Coupling & Abstraction Explosion in Academic Write Guards & SaveChanges Backstop | Major | Architectural Advice | `AcademicWriteGuard.cs`, `ClosedYearBackstop.cs`, `Pencil2DbContext.cs` |
| **ZO-03** | Layer Boundary Inversion & Duplicated Reference Data Resolution in StudentDashboardQuery | Major | Architectural Advice | `StudentDashboardQuery.cs`, `JourneyModels.cs` |
| **ZO-04** | Reinventing Existing Infrastructure — DashboardView Hand-Rolls Bar Geometry | Nit | Architectural Advice | `DashboardViewModel.cs`, `DashboardView.xaml`, `Pencil2.UI/Controls/Charts.cs` |

*Note: In accordance with review instructions, no automated or manual tests were run during this audit.*
