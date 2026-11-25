# Retry execution caveat

Requested provider/model: `claudeAgent` / `gemini-3.8-flash-high`.
Requested provider option: `effort=high`.
Reported executed model: `gemini-3.8-flash-n`.
This retry did not establish execution on the owner's requested model. The original returned reviewer message follows unchanged. It has not been validated by the parent and is not a completed Stage 5 review.

---

# EGM Stage 5 Architecture Review Report: Zoom Out (Skeptical Architect)

## Persona and Scope Inventory

- **Assigned Persona**: `C:\Users\cheka\.codex\plugins\cache\egm\egm\0.1.1\agents\zoom_out.md` (Skeptical Architect / Zoom Out Goldfish)
- **Document Standard**: `C:\Users\cheka\.codex\plugins\cache\egm\egm\0.1.1\resources\document_standards\zoom-out-standard.md`
- **Scope Specification**: `D:\Projects\dotnetschool\docs\reviews\egm-codebase-2026-11-12\review_scope.md`
- **Operating Mode**: Strict read-only review of implemented codebase and current uncommitted working-tree changes.
- **Repository Entry Points Read (all 12)**:
  1. `README.md`
  2. `docs/agents/domain.md`
  3. `GLOSSARY.md`
  4. `docs/adr/0001-import-boundary-and-raw-row-provenance.md`
  5. `docs/adr/0002-import-attempt-lifecycle-and-raw-retention.md`
  6. `dotnet/README.md`
  7. `dotnet/src/README.md`
  8. `dotnet/src/Pencil2.Domain/README.md`
  9. `dotnet/src/Pencil2.Application/README.md`
  10. `dotnet/src/Pencil2.Infrastructure/README.md`
  11. `dotnet/src/Pencil2.App/README.md`
  12. `dotnet/src/Pencil2.UI/README.md`
- **Additional Protocols Read**:
  - `AGENTS.md`
  - `docs/agents/issue-tracker.md`
- **Source Implementations & Tests Inspected**:
  - `dotnet/src/Pencil2.App/Dashboard/DashboardViewModel.cs` (uncommitted)
  - `dotnet/src/Pencil2.App/Dashboard/JourneyModels.cs` (uncommitted)
  - `dotnet/src/Pencil2.App/Dashboard/StudentDashboardQuery.cs` (uncommitted)
  - `dotnet/src/Pencil2.App/Dashboard/Views/DashboardView.xaml` (uncommitted)
  - `dotnet/src/Pencil2.UI/Themes/Tokens.xaml` (uncommitted)
  - `dotnet/tests/Pencil2.App.Tests/DashboardTests.cs` (uncommitted)
  - `dotnet/src/Pencil2.App/Services/DatabaseLifecycle.cs`
  - `dotnet/src/Pencil2.App/Services/GatedUnitOfWork.cs`
  - `dotnet/src/Pencil2.App/Services/GatedBackupService.cs`
  - `dotnet/src/Pencil2.App/Services/AppHostFactory.cs`
  - `dotnet/src/Pencil2.App/Shell/ShellViewModel.cs`
  - `dotnet/src/Pencil2.App/Services/Session.cs`
  - `dotnet/src/Pencil2.Infrastructure/Data/AmbientDbScope.cs`
  - `dotnet/src/Pencil2.Infrastructure/Data/EfUnitOfWork.cs`
  - `dotnet/src/Pencil2.Infrastructure/Backup/EncryptedBackupService.cs`
  - `dotnet/src/Pencil2.Infrastructure/Encryption/SqliteConnectionFactory.cs`
  - `dotnet/src/Pencil2.Infrastructure/Repositories/EfStudentRepository.cs`
  - `dotnet/src/Pencil2.Infrastructure/Repositories/EfImportBatchStore.cs`
  - `dotnet/src/Pencil2.Infrastructure/Data/ClosedYearBackstop.cs`
  - `dotnet/src/Pencil2.Infrastructure/Data/Lookups/LookupSeedData.cs`
  - `dotnet/src/Pencil2.Infrastructure/reference-data/levels.csv`
  - `dotnet/src/Pencil2.Application/Auth/AcademicWriteGuard.cs`
  - `dotnet/src/Pencil2.Application/ImportCenter/ImportPipeline.cs`
  - `dotnet/src/Pencil2.Application/ImportCenter/StudentsCommitter.cs`
  - `dotnet/src/Pencil2.Application/ImportCenter/GradesCommitter.cs`
  - `dotnet/src/Pencil2.Application/ImportCenter/Fet/FetTimetableCommitter.cs`
  - `dotnet/src/Pencil2.Application/Timetable/TimetableWorkspaceSession.cs`
  - `dotnet/src/Pencil2.Domain/Students/Student.cs`
  - `dotnet/src/Pencil2.Domain/Lookups/LookupCatalogs.cs`
  - `dotnet/src/Pencil2.Domain/Importing/ImportBatch.cs`

---

## Findings

### ZO-R1-01: Concurrency Turnstile Layering Breach Leaves Repository Read Queries Ungated During Database Maintenance
- **Severity**: Major
- **Category**: Confirmed defect
- **Source Location**: `dotnet/src/Pencil2.App/Services/DatabaseLifecycle.cs:100-171`, `dotnet/src/Pencil2.App/Services/AppHostFactory.cs:159-161`, `dotnet/src/Pencil2.Infrastructure/Data/AmbientDbScope.cs:31-37`
- **Trigger**: A background or user-initiated exclusive database maintenance operation (`GatedBackupService.RestoreBackupAsync`, `CreateBackupAsync`, or exit backup) executes while standalone read queries (such as `StudentDashboardQuery.GetSnapshotAsync`, student search, student list paging, or timetable loading) are in flight.
- **Observable Consequence**: `DatabaseLifecycle.EnterExclusiveAsync` evaluates `_readers == 0` and grants the exclusive lease immediately because standalone read operations never register with `DatabaseLifecycle.EnterSharedAsync`. When `EncryptedBackupService.RestoreBackupAsync` attempts `File.Move(tempPath, _dbPath, overwrite: true)` and deletes WAL sidecars (`dotnet/src/Pencil2.Infrastructure/Backup/EncryptedBackupService.cs:262-273`), open file handles on Windows raise `IOException: The process cannot access the file because it is being used by another process`. The restore aborts into emergency recovery, or the concurrent in-flight query fails with `SqliteException`.
- **Evidence**:
  1. `DatabaseLifecycle` is placed in `Pencil2.App.Services`, outside the scope of `Pencil2.Infrastructure`.
  2. In `AppHostFactory.cs:159-161`, `DatabaseLifecycle` is wired exclusively as a decorator for `IUnitOfWork` (`GatedUnitOfWork`), which handles only write transactions.
  3. All read queries across repositories bypass `IUnitOfWork` and lease contexts directly via `AmbientDbScope.Lease()` (`dotnet/src/Pencil2.Infrastructure/Data/AmbientDbScope.cs:34-36`), which instantiates `new DbContextLease(_factory.CreateDbContext(), ownsContext: true)`.
  4. While `ShellViewModel.cs:534-535` wraps page navigation activation in `RunSharedAsync`, direct view-model actions (e.g. `DashboardViewModel.RefreshCommand`, search queries, pagination clicks, level switching) call repositories directly without entering `DatabaseLifecycle`.
- **Bounded Next Action**: Relocate or bridge the concurrency gate seam down to `Pencil2.Infrastructure` or `Pencil2.Application.Data` (e.g., an `IDatabaseGate` interface implemented by `AmbientDbScope` or `IDbContextFactory`) so that any context lease takes a shared lease, ensuring exclusive operations block until all active SQLite readers yield.
- **Strongest Counterargument / Cost**: Pushing an async reader-writer gate into synchronous `DbContext` creation or `AmbientDbScope.Lease()` requires careful handling to avoid sync-over-async blocking or performance overhead on high-frequency queries.

---

### ZO-R1-02: Lossy Level Breakdown Aggregation Drops Non-Active Student Accounting and Falsifies Enrollment Rate
- **Severity**: Major
- **Category**: Confirmed defect
- **Source Location**: `dotnet/src/Pencil2.App/Dashboard/DashboardViewModel.cs:584-612`, `dotnet/src/Pencil2.App/Dashboard/StudentDashboardQuery.cs:105-154`, `dotnet/src/Pencil2.App/Dashboard/JourneyModels.cs:74-84`
- **Trigger**: The user clicks any level filter chip (e.g. Level 1 or Level 2) on the Student Journey dashboard for a cohort containing dropout, expelled, or non-enrolled students.
- **Observable Consequence**: The dashboard's `active` student count is forced to equal `match.TotalStudents`, completely discarding student status. Consequently, `EnrollmentRateBadge` is unconditionally calculated as `"التحاق 100%"` (100% Enrollment) even when half the students in the selected level are dropouts or unjoined. This directly contradicts the adjacent `UnjoinedSummary` badge and risk cards.
- **Evidence**:
  1. In `JourneyModels.cs:74-84`, `LevelBreakdown` records only `TotalStudents`, `Males`, and `Females`, omitting active student counts.
  2. In `StudentDashboardQuery.cs:129-153`, `BuildLevelBreakdowns` counts total students, classes, and gender split, but does not aggregate status.
  3. In `DashboardViewModel.cs:591-593`:
     ```csharp
     total = match.TotalStudents;
     active = match.TotalStudents;
     ```
  4. In `DashboardViewModel.cs:634-638`:
     ```csharp
     EnrollmentRateBadge = total > 0 && active == total
         ? "التحاق 100%"
         : ...;
     ```
- **Bounded Next Action**: Add an `ActiveStudents` property to `LevelBreakdown`, populate it in `StudentDashboardQuery.BuildLevelBreakdowns` using `StudentStatus` predicates, and assign `active = match.ActiveStudents` in `DashboardViewModel.ReapplyCurrentSnapshot`.
- **Strongest Counterargument / Cost**: Expands the `LevelBreakdown` record signature and requires minor updates to existing test instantiations.

---

### ZO-R1-03: Cycle-Blind Age Status Logic Hardcoded in Dashboard Labels Normal Secondary Students as Academically Delayed
- **Severity**: Major
- **Category**: Confirmed defect
- **Source Location**: `dotnet/src/Pencil2.App/Dashboard/DashboardViewModel.cs:928-941`, `dotnet/src/Pencil2.App/Dashboard/DashboardViewModel.cs:723-731`, `dotnet/src/Pencil2.App/Dashboard/Views/DashboardView.xaml:543-545`
- **Trigger**: A user inspects an age bar on the Dashboard while in the `secondary_qualifiant` (high school) or `primary` (elementary) cycle.
- **Observable Consequence**: In `secondary_qualifiant`, students normally range from 15 to 18 years old. When the user clicks an age bar for a 15, 16, or 17-year-old student, the inspection chip (`SelectedAgeBar.LegalStatus`) displays `"تأخر بسنة واحدة"` (delayed by 1 year), `"تأخر دراسي"` (academic delay), or `"تأخر دراسي ملحوظ"` (marked academic delay), directly contradicting the banner immediately above it which displays `"الفئات العمرية الاعتيادية للسلك التأهيلي (15 - 18 سنة)"`.
- **Evidence**:
  1. In `DashboardViewModel.cs:723-728`, the view-model correctly determines:
     ```csharp
     bool isQualifiant = string.Equals(CycleCode, "secondary_qualifiant", StringComparison.OrdinalIgnoreCase);
     int maxNormalAge = isQualifiant ? 19 : 16;
     ```
  2. In `DashboardViewModel.cs:928-941`, `DetermineLegalStatus` is a static function receiving only `(int age, bool isPeak)` with a hardcoded threshold:
     ```csharp
     if (age <= 14)
     {
         return isPeak ? "السن القانوني (الذروة)" : "السن القانوني";
     }
     return age switch
     {
         15 => "تأخر بسنة واحدة",
         16 => "تأخر دراسي",
         17 => "تأخر دراسي ملحوظ",
         _ => "فئة تتطلب مواكبة",
     };
     ```
  3. `DetermineLegalStatus` ignores cycle boundaries completely, treating 14 as the universal legal age cutoff.
- **Bounded Next Action**: Supply the cycle baseline or `maxNormalAge` to `DetermineLegalStatus` (or delegate calculation to `Pencil2.Domain.Students.StudentAge`) so that legal status evaluation reflects the selected educational cycle.
- **Strongest Counterargument / Cost**: Requires defining formal legal age ranges per cycle (Primary 6-11, Collegial 12-14, Qualifiant 15-18) in domain models.

---

### ZO-R1-04: Premature In-Transaction In-Memory Side Effects and Concurrent Queries in `FetTimetableCommitter`
- **Severity**: Major
- **Category**: Confirmed defect
- **Source Location**: `dotnet/src/Pencil2.Application/ImportCenter/Fet/FetTimetableCommitter.cs:159-161`, `dotnet/src/Pencil2.Application/Timetable/TimetableWorkspaceSession.cs:161-199`
- **Trigger**: A FET timetable import runs in an environment where `_workspaceSession` is active, and an audit sink or subsequent batch completion step fails, causing the unit-of-work transaction to roll back.
- **Observable Consequence**: The in-memory timetable workspace (`_currentWorkspace`) is reset or modified prior to transaction commit. Furthermore, `NotifyExternalModification` dispatches an unawaited background task `NotifyExternalModificationAsync` that executes `_dataStore.ListByYearAsync(schoolYear, ct)` on a concurrent connection while the ambient write transaction is still executing, risking SQLite lock contention or state inconsistency upon rollback.
- **Evidence**:
  1. In `FetTimetableCommitter.cs:119`, the commit executes inside `_unitOfWork.ExecuteAsync(...)`.
  2. In `FetTimetableCommitter.cs:159-161`, `_workspaceSession?.NotifyExternalModification(...)` is invoked inside `CommitCoreAsync`, before `_unitOfWork` commits.
  3. In `TimetableWorkspaceSession.cs:161-165`, `NotifyExternalModification` triggers `_ = NotifyExternalModificationAsync(...)`, executing unawaited asynchronous queries (`_dataStore.ListByYearAsync`) while the transaction is unresolved.
- **Bounded Next Action**: Invoke `_workspaceSession.NotifyExternalModification` only after `_unitOfWork.ExecuteAsync` returns successfully (e.g., via a post-commit action or hook in `ImportPipeline`), and await or cleanly sequence dependent workspace updates.
- **Strongest Counterargument / Cost**: Requires adding a post-commit callback mechanism to `IImportCommitter` or `ImportPipeline`.

---

### ZO-R1-05: Dashboard Level Resolution Bypasses Canonical Database Lookup Catalog with Ad-Hoc Switch Expression
- **Severity**: Major
- **Category**: Architectural advice
- **Source Location**: `dotnet/src/Pencil2.App/Dashboard/StudentDashboardQuery.cs:118-127`, `dotnet/src/Pencil2.Infrastructure/reference-data/levels.csv:1-10`
- **Trigger**: Running the dashboard in a primary school cycle (`primary`) or with official canonical level codes seeded from `reference-data/levels.csv` (e.g., `1APIC`, `2APIC`, `3APIC`).
- **Observable Consequence**: When students possess official national level codes such as `1APIC`, `2APIC`, or `3APIC`, the switch expression in `StudentDashboardQuery` fails to match and falls back to `"المستوى " + key` (e.g. `"المستوى 1APIC"`). In `primary`, level code `"1"` is erroneously resolved as `"الأولى ثانوي إعدادي"` (1st year collegial).
- **Evidence**:
  1. `StudentDashboardQuery.cs:118-127` implements an ad-hoc private switch:
     ```csharp
     string name = key switch
     {
         "1" => "الأولى ثانوي إعدادي",
         "2" => "الثانية ثانوي إعدادي",
         "3" => "الثالثة ثانوي إعدادي",
         "TC" or "tc" => "الجذع المشترك",
         "1BAC" or "1bac" => "الأولى بكالوريا",
         "2BAC" or "2bac" => "الثانية بكالوريا",
         _ => "المستوى " + key,
     };
     ```
  2. The system already maintains official canonical seeds in `education_levels` via `levels.csv`:
     - `secondary_collegial,1APIC,الأولى إعدادي`
     - `secondary_qualifiant,TC,الجذع المشترك`
- **Bounded Next Action**: Reuse the existing `EducationLevel` / `ILevelStore` lookup mechanism or canonical mappings rather than maintaining a bespoke switch in the presentation query adapter.
- **Strongest Counterargument / Cost**: Fetching education levels from lookup stores adds an extra asynchronous query or caching dependency to `StudentDashboardQuery`.

---

### ZO-R1-06: Dead Geometry Pipeline: `RatioBars` in `DashboardViewModel` Allocates and Computes Unbound Chart Geometry
- **Severity**: Nit
- **Category**: Architectural advice
- **Source Location**: `dotnet/src/Pencil2.App/Dashboard/DashboardViewModel.cs:152`, `dotnet/src/Pencil2.App/Dashboard/DashboardViewModel.cs:692`, `dotnet/src/Pencil2.App/Dashboard/DashboardViewModel.cs:943-954`
- **Trigger**: Any dashboard refresh, filter toggle, or level selection.
- **Observable Consequence**: `DashboardViewModel` continuously computes, re-allocates, and populates `public ObservableCollection<BarPair> RatioBars` via `BuildRatioBars`. However, `RatioBars` has zero bindings in `DashboardView.xaml` (the view renders ratios exclusively via `SubjectRatios` items control), incurring wasted CPU cycles and object allocations.
- **Evidence**:
  1. In `DashboardViewModel.cs:152`, `public ObservableCollection<BarPair> RatioBars { get; } = new();`.
  2. In `DashboardViewModel.cs:692`, `Replace(RatioBars, BuildRatioBars(currentRatios));`.
  3. Grep search across `dotnet/src/Pencil2.App/Dashboard/Views/DashboardView.xaml` confirms no binding to `RatioBars` exists (the UI binds to `SubjectRatios`).
  4. Grep search across `dotnet/tests` confirms zero test coverage for `RatioBars`.
- **Bounded Next Action**: Delete `RatioBars`, `BuildRatioBars`, and associated dead code from `DashboardViewModel.cs`.
- **Strongest Counterargument / Cost**: Minimal overhead; might have been retained for planned future chart views.

---

### ZO-R1-07: Static Unvarying Season Progress and Milestone Timelines in Historical Year Browsing
- **Severity**: Nit
- **Category**: Architectural advice
- **Source Location**: `dotnet/src/Pencil2.App/Dashboard/DashboardViewModel.cs:124-125`, `dotnet/src/Pencil2.App/Dashboard/DashboardViewModel.cs:477-487`, `dotnet/src/Pencil2.App/Dashboard/StudentDashboardQuery.cs:383-409`
- **Trigger**: A user browses a historical or future school year via the top-bar session year selector.
- **Observable Consequence**: The dashboard's `SeasonProgressPercent` is permanently hardcoded to `55` (`"55%"`), rendering an unvarying progress bar in `DashboardView.xaml:840` regardless of the school year. Additionally, `BuildMilestones` marks December as `Primary` ("المرحلة الحالية") and February as `Danger` ("محطة قادمة") even for historical school years that concluded in the past.
- **Evidence**:
  1. In `DashboardViewModel.cs:124-125`:
     ```csharp
     private int _seasonProgressPercent = 55;
     private string _seasonProgressText = "55%";
     ```
     Neither field is ever dynamically calculated or updated.
  2. In `StudentDashboardQuery.cs:399-404`, milestone statuses are statically assigned to enum constants regardless of whether the selected year is historical.
- **Bounded Next Action**: Compute `SeasonProgressPercent` dynamically from the current date relative to the academic calendar window (1 August to 31 July), clamping to 100% for past years, and adjust `MilestoneKind` based on calendar comparison.
- **Strongest Counterargument / Cost**: Progress and milestones may be intended as an illustrative static template rather than real-time telemetry.

---

## Limitations

- **No tests were run**: As mandated by the Stage 5 review instructions, this review was conducted in a strictly read-only mode without executing test suites (`dotnet test`), running migrations, launching the WPF application, or modifying any workspace files.
- **Local Static Inspection Scope**: Review was limited to static source code, project boundaries, XML/XAML definitions, and uncommitted working tree changes within `D:\Projects\dotnetschool\dotnet`.
- **ADR Status**: Proposed requirements from ADR-0002 (such as raw evidence retention) were verified to remain disabled (`RawCoverage = "not_captured"`), aligning with the accepted baseline.
docs/audits/legacy-import-audit-runbook.md
# Legacy SQLite Import Audit Runbook

A safe, reproducible procedure for extracting and analyzing lookups from a legacy Electron SQLite database.

## Safety Rules

- Never connect directly to a production database file.
- Always work on a timestamped copy:
  `cp /path/to/school.db ./legacy-audit-YYYYMMDD.db`
- Open SQLite connections in read-only mode:
  `sqlite3 "file:legacy-audit-YYYYMMDD.db?mode=ro"`
- Do not modify, rename, or delete the original legacy file.

## Prerequisites

- `sqlite3` CLI (version 3.35 or higher recommended).
- The audit SQL script: `docs/audits/legacy-lookups-audit.sql`.
- A temporary directory for output files.

## Step 1: Copy and Verify the Database

```bash
mkdir -p ./audit-run-$(date +%Y%m%d)
cd ./audit-run-$(date +%Y%m%d)

# Copy the legacy database
cp /path/to/legacy-database.db ./audit-target.db

# Verify read-only access and schema presence
sqlite3 "file:audit-target.db?mode=ro" ".tables"
```

Expected output: should list legacy tables including `institution_cycles`,
`students`, `grades`, `teachers`, `absence_records`, etc.

## Step 2: Run the Audit Script

Run the extraction script against the read-only copy and capture the output:

```bash
sqlite3 "file:audit-target.db?mode=ro" < /path/to/legacy-lookups-audit.sql > audit-results.txt
```

To run individual sections interactively:

```bash
sqlite3 "file:audit-target.db?mode=ro"
# Then paste specific query blocks from legacy-lookups-audit.sql
```

## Step 3: Extract Machine-Readable CSVs

For tables requiring programmatic analysis (e.g., alias matching), export to CSV:

```bash
# Cycle access
sqlite3 -header -csv "file:audit-target.db?mode=ro" \
  "SELECT id, cycle_code, is_active FROM institution_cycles ORDER BY id;" \
  > cycles.csv

# Student level codes and labels
sqlite3 -header -csv "file:audit-target.db?mode=ro" \
  "SELECT DISTINCT level, COUNT(*) AS student_count FROM students WHERE level IS NOT NULL GROUP BY level ORDER BY student_count DESC;" \
  > student-levels.csv

# Grade subject codes and labels
sqlite3 -header -csv "file:audit-target.db?mode=ro" \
  "SELECT DISTINCT subject_code, subject_name, COUNT(*) AS grade_count FROM grades WHERE subject_code IS NOT NULL GROUP BY subject_code, subject_name ORDER BY grade_count DESC;" \
  > grade-subjects.csv

# Section names across cycles
sqlite3 -header -csv "file:audit-target.db?mode=ro" \
  "SELECT DISTINCT class_name, COUNT(*) AS count FROM students WHERE class_name IS NOT NULL GROUP BY class_name ORDER BY class_name;" \
  > sections.csv
```

## Step 4: Analyze Findings

Use the output from Step 2 and Step 3 to answer the following questions:

| Question | Section in Audit Script | Finding / Action |
|----------|------------------------|------------------|
| What cycles are present in this database? | Section 1 | Map to `primary`, `secondary_collegial`, or `secondary_qualifiant`. Flag non-standard codes. |
| Which cycles are actively used by students/grades? | Section 1 | Inactive or empty cycles may be retired or imported as disabled. |
| Are there unrecognized student level codes? | Section 2 | Cross-reference against `CollegialLevels` and `QualifiantLevels`. Non-matches need alias entries or migration fallback rules. |
| Are there unrecognized subject codes in grades? | Section 3 | Cross-reference against `SubjectCatalog`. Non-matches need alias entries. |
| Are there orphaned grades (no student match)? | Section 3 | Document count; these will be skipped or quarantined during import. |
| Are there teacher specialties that don't map to subjects? | Section 4 | Match against canonical subject codes; unmapped specialties become unlinked teacher records. |
| Are absence reason codes standard? | Section 5 | Check for custom or free-text reason strings; normalize to canonical absence reasons. |
| Are evaluation periods consistently numbered? | Section 6 | Check for period numbers outside 1-4; map to term/period structure. |

## Step 5: Document and Archive

1. Save the raw output: `audit-results.txt` and generated CSVs in the run directory.
2. Produce a normalization mapping document if unrecognized codes were found.
3. Remove the working copy when analysis is complete:
   ```bash
   rm audit-target.db
   ```
4. Check in the analysis summary (not the raw database) to `docs/audits/findings-YYYYMMDD.md`.

## Step 6: Normalization Policy Generation

Once Step 4 analysis is complete:

1. Review the generated CSVs against standard catalogs:
   - Cycles: `src/Pencil2.Domain/Grading/CycleCodes.cs`
   - Levels: `src/Pencil2.Domain/Grading/CollegialLevels.cs`, `QualifiantLevels.cs`
   - Subjects: `src/Pencil2.Domain/Grading/SubjectCatalog.cs`
2. For each unmapped value, determine the policy:
   - **Canonical alias**: map to an existing canonical code with an alias entry.
   - **New canonical entry**: the legacy value represents a valid concept not yet in the catalog.
   - **Drop / quarantine**: invalid, test, or hopelessly corrupted data to be excluded from import.
3. Update `src/Pencil2.Infrastructure/Importer/` mapping tables accordingly.
4. Record all policy decisions in `docs/audits/normalization-policy.md`.

---

## Appendix: Legacy Attadbir MDB Export Extraction

When migrating legacy Attadbir desktop data (traditionally stored in Microsoft Access `.mdb` format), direct MDB connectivity is not supported in the .NET 10 cross-platform stack. The official migration path relies on CSV exports generated via the `attadbir-data-audit` CLI tool or manual Access export.

### Attadbir Safety Rules

- Never export from a running Attadbir instance; ensure Access is closed so lock files (`.ldb`) are released.
- Export all tables to UTF-8 encoded CSV files.
- Verify column headers against the expected French legacy names before running import verification.

### Expected Attadbir Export Files

| Legacy Table / View | Export Filename | Target Pencil2 Domain |
|---------------------|-----------------|----------------------|
| `Eleves` / `Inscriptions` | `students.csv` | `Pencil2.Domain.Students` |
| `Notes` / `Evaluations` | `grades.csv` | `Pencil2.Domain.Grading` |
| `Absences_Eleves` | `absences.csv` | `Pencil2.Domain.Absences` |
| `Personnel` / `Enseignants` | `teachers.csv` | `Pencil2.Domain.Teachers` |
| `Classes` / `Divisions` | `sections.csv` | `Pencil2.Domain.Lookups` |

### Verifying Attadbir CSV Structure

Before staging an Attadbir import, run the validation script against the exported folder:

```bash
# Verify UTF-8 encoding (no BOM or clean UTF-8 BOM)
file -bi students.csv grades.csv absences.csv teachers.csv

# Inspect column headers
head -n 1 students.csv
# Expected headers include: Code_Eleve (or CNE/Massar), Nom, Prenom, Date_Naiss, Sexe, Classe, Niveau

head -n 1 grades.csv
# Expected headers include: Code_Eleve, Matiere, Note, Periode, Session
```

If encoding is `iso-8859-1` / `windows-1256`, transcode to UTF-8 before proceeding:

```bash
iconv -f WINDOWS-1256 -t UTF-8 students.csv > students-utf8.csv
mv students-utf8.csv students.csv
```

Document all Attadbir-specific alias discoveries in `docs/audits/findings-YYYYMMDD.md` alongside SQLite legacy findings.

