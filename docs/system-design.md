# Pencil2 — System Design & Architecture Overview

![Pencil2 project dependencies and layer responsibilities](./assets/pencil2-system-architecture.svg)

## 1. High-Level Architecture

**Pencil2** ([`dotnet/Pencil2.sln`](../dotnet/Pencil2.sln)) is a **.NET 10 Windows desktop (WPF)** school management system. It follows **Clean Architecture** across five projects under [`dotnet/src/`](../dotnet/src/README.md). The desktop app runs with a local SQLite database and enables SQLCipher encryption by default.

### Dependency & Build Rules

- `Pencil2.Domain` has zero project dependencies. `Pencil2.Application` depends only on `Pencil2.Domain`. `Pencil2.Infrastructure` implements application ports and references Domain and Application. `Pencil2.App` is the composition root and references all four projects. `Pencil2.UI` has zero project dependencies.
- Domain and Application target `net10.0`. App, Infrastructure, and UI target `net10.0-windows`.
- [`dotnet/Directory.Build.props`](../dotnet/Directory.Build.props) enables nullable reference types, warnings as errors, recommended analysis, and code-style enforcement during builds. [`dotnet/Directory.Packages.props`](../dotnet/Directory.Packages.props) holds package versions.

---

## 2. Layer-by-Layer Breakdown

### A. Database & Persistence ([`Pencil2.Infrastructure`](../dotnet/src/Pencil2.Infrastructure/README.md))

- **Engine and encryption.** EF Core 10 uses SQLite with `SQLitePCLRaw.bundle_e_sqlcipher`. Encrypted startup checks `PRAGMA cipher_version`. The connection factory applies the key with `sqlite3_key` before the connection pragmas and validation query. [`SqliteConnectionFactory`](../dotnet/src/Pencil2.Infrastructure/Encryption/SqliteConnectionFactory.cs)
- **Schema and mappings.** [`Pencil2DbContext`](../dotnet/src/Pencil2.Infrastructure/Data/Pencil2DbContext.cs) is partial. [`Pencil2DbContext.Modules.cs`](../dotnet/src/Pencil2.Infrastructure/Data/Pencil2DbContext.Modules.cs) declares EF sets and wires module entity mappings. The schema covers students and profiles, absences and correspondence, staff and timetable, grading and issuance, lookup and stage rules, identity, the school calendar, import attempts, and audit. Use the mappings and [`Migrations/`](../dotnet/src/Pencil2.Infrastructure/Migrations/README.md) for physical table names and schema history.
- **Persistence conventions.** Mapped `DateTime` values use ISO-8601 UTC `TEXT`. Runtime connections enable WAL and foreign keys. Foreign-key deletes default to `Restrict`. The EF audit interceptor converts tracked deletes for `ISoftDeletable` entities into `DeletedAt` updates, and global query filters hide soft-deleted records from normal queries.
- **Write backstops.** `Pencil2DbContext.SaveChanges` runs `ClosedYearBackstop`, `RulePolicyWriteGuard`, `PublishedRuleRowGuard`, and `CalculationIssuanceGuard`. These checks apply on the tracked EF save path. Exact-effect correction plans are validated by `RequireValidCorrections` before `EfUnitOfWork` commits. SQLite separately enforces the foreign keys, uniqueness, and check constraints defined in its schema. [`EfUnitOfWork`](../dotnet/src/Pencil2.Infrastructure/Data/EfUnitOfWork.cs)
- **Audit and backups.** `AuditSaveChangesInterceptor` persists audit entries with the associated audited EF writes and masks fields configured for redaction. In encrypted mode, `EncryptedBackupService` creates encrypted SQLite copies with a SHA-256 manifest and a `.keys.json` recovery sidecar when key material is available. [`Audit interceptor`](../dotnet/src/Pencil2.Infrastructure/Audit/AuditSaveChangesInterceptor.cs) · [`Backup service`](../dotnet/src/Pencil2.Infrastructure/Backup/EncryptedBackupService.cs)

### B. Domain Layer ([`Pencil2.Domain`](../dotnet/src/Pencil2.Domain/README.md))
- Pure C# business models, invariants, and calculations (`net10.0`) organized into 12 domain packages: `Absences`, `Calendar`, `Common`, `Grading`, `Identity`, `Importing`, `Issuance`, `Lookups`, `Profile`, `Staff`, `Students`, and `Teachers`.
- Owns core domain rules including derivation of the **Current school year** (1 August through 31 July), half-up grade rounding and mention scales, medical certificate range expansion, and stage/coefficient models. [`GLOSSARY.md`](../GLOSSARY.md)

### C. Application Layer ([`Pencil2.Application`](../dotnet/src/Pencil2.Application/README.md))

- Coordinates use cases for students, absences, grades and grading, teachers and staff, timetable, exams, profiles, stage rules, imports, issuance, calendar, settings, aliases, levels, and authentication.
- **Authorization.** Year-scoped academic commands use the applicable capability and cycle checks and validate writability of the **Data school year**, including confirmed corrections where allowed. Global administrative changes use their own capability checks. Sign-in applies authentication and lockout rules. [`AcademicWriteGuard`](../dotnet/src/Pencil2.Application/Auth/AcademicWriteGuard.cs) · [`LoginService`](../dotnet/src/Pencil2.Application/Auth/LoginService.cs)
- **Transactions.** Calls wrapped in `IUnitOfWork.ExecuteAsync` share one context and transaction with nested units on the same async flow. The outer unit commits after the work and correction validation succeed. Some commands save through a standalone repository context.
- **Fail-closed grading.** `StudentAverages` computes term averages using the applicable rules from `StageRuleResolver`. Unavailable or missing rules can block official export. [`StudentAverages`](../dotnet/src/Pencil2.Application/Grades/StudentAverages.cs) · [`StageRuleResolver`](../dotnet/src/Pencil2.Application/StageRules/StageRuleResolver.cs)
- **Import lifecycle.** The current pipeline binds previews to the actor and cycle and checks source hashes. Opaque tokens expire after 30 minutes by default and are invalidated on context changes. The stage store keeps preview data in memory and has no aggregate memory cap. The durable ledger tracks attempt metadata. A crash after the attempt starts and before the data transaction commits can leave a `Started` record. [Preview store](../dotnet/src/Pencil2.Application/ImportCenter/ImportStageStore.cs) · [Import crash tests](../dotnet/tests/Pencil2.Infrastructure.Tests/ImportCenter/ImportBatchCrashTests.cs)
- **Import targets.** Typed source envelopes are part of the accepted target in [ADR-0001](./adr/0001-import-boundary-and-raw-row-provenance.md). Raw-row retention and startup reconciliation of abandoned `Started` attempts remain proposed in [ADR-0002](./adr/0002-import-attempt-lifecycle-and-raw-retention.md). Raw-row retention is disabled.

### D. UI Design System ([`Pencil2.UI`](../dotnet/src/Pencil2.UI/README.md))

- Arabic RTL-first WPF component library (`urn:pencil2-ui`) with light and dark theme dictionaries, design tokens, typography, and `Pencil.ReducedMotion` support.
- Provides shared controls, a gallery, and icons with explicit RTL directional glyph mapping.

### E. Desktop Shell & Composition ([`Pencil2.App`](../dotnet/src/Pencil2.App/README.md))

- **Host and lifecycle.** The shell uses Serilog and `Microsoft.Extensions.Hosting` with `ValidateOnBuild` and `ValidateScopes`. `SingleInstanceService` acquires a named mutex per data directory. Startup unlocks the database, runs migrations, and seeds data.
- **Concurrency.** `DatabaseLifecycle` gives waiting exclusive work precedence over new shared entrants. `GatedUnitOfWork`, shell page activation, and selected import and maintenance paths take shared access. Backup creation, service-level restore, and key promotion use exclusive access. Standalone repository calls can open a context outside the turnstile. [`DatabaseLifecycle`](../dotnet/src/Pencil2.App/Services/DatabaseLifecycle.cs) · [`AmbientDbScope`](../dotnet/src/Pencil2.Infrastructure/Data/AmbientDbScope.cs) · [Standalone student create](../dotnet/src/Pencil2.Application/Students/StudentCommands.cs)
- **Session and navigation.** `AppSession` tracks the active user, `CycleCode`, and **Session school year**. Pages use CommunityToolkit.Mvvm with dirty-page navigation guards and role-based page access.
- **Document output and import.** QuestPDF renders PDFs in the App project. WebView2 displays the PDF preview, and native printing uses WPF `FlowDocument`. Infrastructure owns the spreadsheet, CSV, and XML readers. [Document output](../dotnet/src/Pencil2.App/Common/Documents/README.md) · [Import readers](../dotnet/src/Pencil2.Infrastructure/ImportCenter/Readers/README.md)

```text
Pencil2.App
  |-- QuestPDF ---------------------> WebView2 preview / PDF export
  |-- WPF FlowDocument -------------> Windows print queue
  |-- Gated work / page activation -> DatabaseLifecycle (shared) ----+
  |-- Backup / restore / rekey -----> DatabaseLifecycle (exclusive) -+
  `-- Standalone database commands ----------------------------------+
                                                                     v
                                         Infrastructure / EF Core / SQLCipher
```

---

## 3. Verification, Parity & Tooling


- Four xUnit test projects cover Domain, Application, Infrastructure, and App. Source-level architecture checks cover authorization conventions, MVVM, and logging. Other suites cover golden parity, theme token parity, migration integrity, and failure paths such as import interruption and backup recovery.
- Reference JSON fixtures under `dotnet/fixtures/golden/` cover averages, thresholds, risk, permissions, timetable, lockout, and aliases for legacy parity checks.
- The standalone tools are `NavPerf` for navigation and UI stalls, `PdfSpike` for PDF layout, `SyntheticDb` for synthetic data, `GoldenGen` for legacy fixtures, and `ImportBatchCrashProbe` for process interruption tests.

## 4. Operational & Performance Attributes

The intended deployment is one Windows workstation per live database. Startup takes a safety backup before migrating an existing database with pending migrations. Normal shutdown gives the exit backup a 30-second wait budget and can close after a failed or timed-out attempt. Rotation controls which sets survive. The recovery point depends on the most recent usable backup available to the operator. [Startup coordinator](../dotnet/src/Pencil2.App/Startup/StartupCoordinator.cs) · [Shutdown coordinator](../dotnet/src/Pencil2.App/Shell/ShutdownCoordinator.cs)

### Recovery decision and acceptance

Automatic local backups default to the `backups/` subdirectory of the live database's data directory. Authorized staff can also trigger **Backup** from the shell top bar to choose an off-machine folder or USB drive and export a verified `.db`, `.db.manifest.json`, and `.db.keys.json` set directly without rotating pre-existing files in that folder. Operators can launch `Pencil2.App.exe --restore-backup` to restore a portable encrypted backup before the desktop shell opens. Recovery holds the same data-directory mutex as normal startup through validation and replacement. It uses the existing destination encryption key or provisions a new one for a blank installation. In-app restore would require verified quiescence across all database access paths before replacing the live file. [Operator runbook](../dotnet/release/README.md#restore-an-encrypted-backup) · [Backup configuration](../dotnet/src/Pencil2.App/Services/AppHostFactory.cs) · [Portable restore service](../dotnet/src/Pencil2.Infrastructure/Backup/EncryptedBackupService.cs)

The milestone is accepted when an operator can complete this drill using synthetic school data and the packaged Windows release:

1. Start with a clean Windows profile without access to the original profile or its DPAPI slot. Use an off-machine copy of an encrypted backup, its manifest, and its key sidecar. Supply the matching recovery key from separate custody.
2. Use the recovery workflow to provision the destination encryption key and restore the backup. Confirm that normal app startup against the destination data directory is blocked while recovery holds the mutex.
3. Open Pencil2 and verify the restored **Data school year** and known fixture records, such as a student, an absence, and a grade. Record the age of the restored backup and the elapsed recovery time.
4. Repeat against an existing encrypted destination whose database key differs from the backup's. Exercise a wrong recovery key, a corrupted backup, and a cancelled restore. After each attempt, reopen the destination and verify that its original fixture records and encryption key still work. Keep the off-machine backup set available for another attempt.

**Drill passed on 17 November 2026.** The published Windows x64 app restored a synthetic backup through its recovery window in a clean Windows Sandbox profile. The source DPAPI slot was unavailable. Recovery blocked a competing launch for the same data directory. The restored admin authenticated and the student, absence, and grade matched the **Data school year** 2026/2027. Wrong-key, corrupted-backup, and cancellation checks each preserved the existing encrypted destination and its original records. The timed automated restore and verification took 23.6 seconds. The backup was 97.4 seconds old at verification.

For the single-workstation pilot, the designated Pencil2 app user owns backup and recovery. The pilot owner assigns or performs backup verification and off-machine copying, separate recovery-key custody, and restore rehearsals. The pilot starts with a backup checkpoint each working day and a restore rehearsal before rollout and once per school term. The app user chooses an off-machine folder or USB drive and verifies a synthetic restore from that location against the pilot limits before school data is used. [Pilot handoff](../dotnet/release/README.md#school-pilot-backup-and-recovery-handoff)

### Performance baseline

The 17 November 2026 workstation baseline identified Student Files as the slowest measured route. A focused comparison on the same 2,000-student fixture reduced median repeat navigation from 24.46 seconds to 0.42 seconds by giving the roster a bounded viewport. The baseline also records import memory and duration, backup duration, gate wait, and the first encrypted query after backup. [Workstation baseline and layout follow-up](./audits/pencil2-performance-baseline-2026-11-17.md#student-files-layout-follow-up)

The designated pilot PC completed the eight-route `NavPerf` workload on synthetic data. Daily Absence had the longest repeat navigation and dispatcher stall. Seven routes exceeded the proposed 100 ms maximum repeat stall. When rerunning the pilot, capture the hardware, build, fixture size, route order, and maximum stall alongside the import and backup measurements. [Pilot PC validation](./audits/pencil2-performance-baseline-2026-11-17.md#pilot-pc-validation) · [Navigation targets](./audits/page-navigation-diagnostic-2026-11-01.md)

## 5. Structural & Maintainability Attributes

The composition root contains both live adapters and fail-closed `UnavailablePort` registrations, including the exam schedule service and generic report renderer. Use the [composition root](../dotnet/src/Pencil2.App/Services/AppComposition.cs) to determine which ports are usable. The App project's feature-specific PDF renderers already serve their own document flows.

The main change points are the import adapters for external file formats, Application use cases for academic workflows, and the App's document output for either PDF or native printing. Keep their integration evidence close to the change. Use import crash tests for commit-boundary changes, populated migration tests for schema upgrades, and database lifecycle tests when adding paths that coordinate with exclusive maintenance. [Schema integrity tests](../dotnet/tests/Pencil2.Infrastructure.Tests/Data/SchemaIntegrityConstraintTests.cs) · [Database lifecycle tests](../dotnet/tests/Pencil2.App.Tests/Services/DatabaseLifecycleTests.cs)

## 6. Security, Data & Cost

- **Encryption and recovery.** Deployment uses encryption by default, with an explicit `Encryption:Enabled=false` configuration for plaintext development use. In `keys.json` v2, DPAPI for the current Windows user and the recovery key wrap the master key. First-run setup also enrolls an admin password slot. After startup recovery, the destination uses DPAPI and its recovery key for database unlock and the backed-up accounts for app sign-in. Recovery over an existing installation retires the previous database password slot. The master key seals the database key. Database-key rotation retains the master key, as described in the [threat model](./dotnet-migration/threat-model.md). Portable backup sidecars omit the password slot. Cross-profile recovery uses the key that was valid when the backup was taken.
- **Retention and data locations.** Local backup rotation keeps the ten newest sets, the newest set for each of the fourteen most recent local dates with backups, and the three newest pre-migration sets by default. The database audit purge defaults to 730 days. Serilog retains fourteen rolling log files. Exported documents and the original import files have separate filesystem lifecycles. Assign responsibility for their storage and retention and for copies kept outside the workstation. [Backup retention](../dotnet/src/Pencil2.Infrastructure/Backup/BackupRetention.cs) · [Audit retention](../dotnet/src/Pencil2.Infrastructure/Audit/AuditRetentionService.cs) · [File logging](../dotnet/src/Pencil2.App/Services/AppLogging.cs)
- **Deployment and operating cost.** Budget disk space for the live database, retained copies, and the temporary restore and safety copies. Account for staff time to take backup copies off the workstation, rehearse recovery, and service the packaged Windows x64 deployment. The [release runbook](../dotnet/release/README.md) covers the self-contained app and bundled offline WebView2 installer. PDF preview requires WebView2, and native printing remains available without it. The app configures QuestPDF in Community mode. Confirm the licensing basis when the deployment context changes. [QuestPDF configuration](../dotnet/src/Pencil2.App/Common/Documents/PdfFontRegistry.cs)
