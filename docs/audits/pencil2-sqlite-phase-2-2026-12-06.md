# Pencil2 SQLite audit, Phase 2

**6 December 2026 · Read-only analysis of the installed database through migration 0032**

**Fix school-file letter auditing first.** All five letter audit events contained an unmasked student name **and** student code in their after-image. All five lacked an education cycle. This is an observed additional copy of personal data inside the encrypted database. External disclosure was not established. Both fields can be redacted without changing what appears on the issued letter.

The live database passed `integrity_check` and had **zero declared FK violations**. Eighteen business-key collision queries returned **zero groups**. Fifteen pending transfers still have no active roster match in their year and cycle. Preserve those records. Grade hardening remains the first academic constraint priority while the grade and undo tables are empty.

## Evidence and scope

The target was `%LOCALAPPDATA%\Pencil2\pencil2.db` at `20261205233110_0032_SchoolFileCorrespondence`. The counts agree with Phase 1: **61 application tables, 4,874 application rows, and 31 empty application tables**. Queries ran through SQLCipher using an unpooled, immutable read-only connection, with writers excluded and no journal sidecar present. The current working-tree source informed the path review. The SQL companion records 71 named checks and their bound query shapes. The supplemental file, audit-property, Arabic normalization, and physical-page measurements returned aggregates or database row IDs. [Phase 1 schema and source inventory](pencil2-sqlite-phase-1-2026-12-06.md) · [read-only SQL checks](pencil2-sqlite-phase-2-checks.sql)

Indexes, statistics and timing experiments used a synthetic in-memory database. Backup-service tests ran against their own fixtures. The installed database, backups, key material, and application source received no changes from this audit.

## Findings and disposition

| Priority | Evidence | Action for an approved implementation |
|---|---|---|
| **High · confirmed** | All 5 `SchoolFileLetter` audit after-images include both student fields unmasked, and 5/5 events lack cycle scope. Five current letters have a valid active transfer with resolvable year and cycle. | Redact both fields in EF audit metadata and derive the cycle from the owning transfer. Test ordinary insert and update, dispatch, and receipt. Review the five historical events and backup retention separately with the data owner. Keep the issued document intact. [SchoolFileLetterConfiguration.cs L12](../../dotnet/src/Pencil2.Infrastructure/Data/SchoolFileLetterConfiguration.cs#L12) · [AuditSaveChangesInterceptor.cs L343](../../dotnet/src/Pencil2.Infrastructure/Audit/AuditSaveChangesInterceptor.cs#L343) |
| **High · structural** | The grade and grade-undo tables contain 0 rows. SQLite permits invalid marks, arbitrary absence values, and a numeric mark together with a justified absence. The ordinary grade-sheet UI invokes the validator; shared ordinary writes do not consistently enforce it. | Validate at the service/import boundary and add DB checks on the grade and both old/new history pairs. Preserve a missing pre-insert value and legitimate empty states. Confirm the primary scale before narrowing it. [GradesViewModels.cs L623](../../dotnet/src/Pencil2.App/Grades/GradesViewModels.cs#L623) · [GradeStore.cs L323](../../dotnet/src/Pencil2.Application/Grades/GradeStore.cs#L323) |
| **High · structural** | Among 25 transfers, 10 links passed existence, student, year, cycle, date, and direction checks. No active movement was reused. All cycles resolve. Generic transfer auditing and a declared scoped movement FK are missing. | Preserve 15 pending imports. Add redacted, cycle-scoped auditing. Preflight and add a nullable movement/year/cycle FK with matching parent alternate key, a cycle FK, and a partial unique movement index if one active transfer per movement is approved. |
| **High · ownership** | The direct EF year guard selects entities with `SchoolYear` and selected rule children. Letters, qualifications, and service-history children derive their year from a parent. Ordinary letter repository queries validate transfer scope. No affected letter had a missing/archived parent; there are 0 qualification and service-history rows. | Resolve both old and new parent years during child saves. Cover direct EF insert/update/delete, reassignment, and authorized historical correction on test fixtures. [ClosedYearBackstop.cs L100](../../dotnet/src/Pencil2.Infrastructure/Data/ClosedYearBackstop.cs#L100) · [EfSchoolFileLetterStore.cs L22](../../dotnet/src/Pencil2.Infrastructure/Repositories/EfSchoolFileLetterStore.cs#L22) |
| **High · lifecycle** | Across 69 declared or transfer/movement checks with a soft-deletable parent, zero current child rows pointed at archived parents. Four additional attendance, correspondence and certificate owner checks also returned zero. A student deletion explicitly unlinks transfers and archives several children; the enumerated cascade omits grades. Teacher deletion archives the teacher. | Define active-child handling per relationship. Exercise student grades and teacher assignments before broadening deletion. Frozen certificates and results require historical access. [EfStudentRepository.cs L617](../../dotnet/src/Pencil2.Infrastructure/Repositories/EfStudentRepository.cs#L617) · [EfTeacherRepository.cs L85](../../dotnet/src/Pencil2.Infrastructure/Repositories/EfTeacherRepository.cs#L85) |
| **High · potential** | Transfer lookup uses a case-insensitive C# dictionary after SQL filters a binary code. No active student-code/year group collides under trimmed ASCII case folding in this snapshot. | Agree on the identifier normalization contract and apply it consistently at import, storage and lookup. Rerun the preflight before deployment. [EfStudentTransferStore.cs L151](../../dotnet/src/Pencil2.Infrastructure/Repositories/EfStudentTransferStore.cs#L151) |
| **Medium · identity** | One user exists. Trimmed case-insensitive email/name checks and cross-user username-to-email checks returned zero collisions. Email uniqueness and login comparison still use different collations. | Align login and uniqueness for nonblank email, preserve optional email, and return the localized duplicate error. [EfIdentityStores.cs L119](../../dotnet/src/Pencil2.Infrastructure/Repositories/EfIdentityStores.cs#L119) |
| **Medium · issued records** | All 4 work certificates pass year-scoped teacher, number and language checks. The unconditional letter batch/transfer index currently prevents reuse after soft deletion; active/archived pair conflicts are zero. | Add the certificate owner FK and checks described in Phase 1. Confirm letter reissue/idempotency semantics before changing the batch index. Include restore conflicts in tests. |
| **Medium · native provider and file access** | `trusted_schema=1` on the keyed audit connection. ACLs give the local sandbox group inherited read access to the DB, wrapped-key file, backup directory and logs. Runtime SQLite is 3.39.2 with FTS enabled. | Confirm approved local readers with the owner. Test `trusted_schema=OFF` against migrations and imports; qualify a supported SQLCipher 4.x provider against existing encrypted files. Details below. |
| **Low · actual format exception** | Of 30 date-column checks, one field failed: `teacher_profile_details.institution_appointment_date`, row **7**. The value also failed the tested canonical legacy `dd/MM/yyyy` pattern. The UI writes `yyyy-MM-dd` and accepts a legacy display format. | Have the authorized operator inspect the original source for row 7; preserve the original until the date is confirmed. No automatic parsing or replacement. [TeacherWorkspaceViewModel.Rows.cs L115](../../dotnet/src/Pencil2.App/Teachers/TeacherWorkspaceViewModel.Rows.cs#L115) |
| **Low · documented choices** | 37 school-year field checks found no malformed or nonconsecutive year strings. No inconsistent non-null attendance/correspondence owner was found. The 1,775 roster entries belong to one year and the lazy calendar is empty. | Keep the annual student model, optional calendar, and legacy application-enforced owners. Couple any snake_case rename in 0031/0032 tables to an approved rebuild and include importer compatibility tests. |

### Academic data rules

- **Marks and averages.** The 28 domain/ownership checks returned zero exceptions apart from the 15 expected pending roster matches. They covered 0–20, numeric storage classes, the justified-absence marker and its exclusion with a mark, old/new import undo, nonnegative absence quantities, calculated averages, and duplicated student identifiers across eight tables. Several of these tables are empty. The present code uses a 20-point scale. The business owner still needs to confirm whether primary input is 0–10 or 0–20. If primary input differs from the reporting scale, define conversion and rollback semantics before implementation.
- **Years, dates, and attribution.** All 85 tested creation/update timestamp columns passed a SQLite parse plus explicit UTC-text shape check on non-null values. Civil dates should retain date-only meaning. The two observed non-null actor populations were 2,078 integer audit-log actors and 7 integer import-batch actors. Non-null actor references in the three operational ledgers all resolved. Preserve text/system attribution in frozen results. The self-referencing council revision cycle check returned zero; the council table is empty.
- **Legacy subjects.** There are zero grades to backfill here. Both subject fields still have catalog FKs and distinct live code paths. Filtering, sorting, and fallback resolution use `subject`; canonical assessment lookups use `subject_code`. Preserve both legacy active unique indexes. Rehearse canonical backfill on a populated historical copy, compare grade identities, results and undo, then switch readers before any retirement. [EfGradeStore.cs L54](../../dotnet/src/Pencil2.Infrastructure/Repositories/EfGradeStore.cs#L54) · [EfGradeStore.cs L442](../../dotnet/src/Pencil2.Infrastructure/Repositories/EfGradeStore.cs#L442)
- **Model and normalization.** Annual roster rows represent different enrollments across years. Issued documents, council decisions, grading snapshots, and historical audit entries deliberately copy facts. Timetable JSON holds versioned schedule data. Keep those copies stable. For mutable duplicated facts, compare against the scoped owner at write time. Four composite primary keys serve catalog or association tables (`education_levels`, `stream_master`, `page_role_access`, `user_cycle_access`); replacing them adds migration cost without a demonstrated integrity gain. Keep current integer IDs, explicit lookup keys, existing grade storage, and EF migration history. No cross-machine identity requirement was established.
- **Lifecycle source review.** Student deletion runs in an application unit of work and explicitly clears transfer movement links; year clearing also archives the scoped transfers and their letters. Teacher delete has no corresponding dependent scan in its repository. Movement correction reloads the active owner and validates section scope. The section store reads active sections; the reviewed store has no standalone deletion operation. Test archival via other write paths and representative non-empty dependents. An EF filter can hide an archived owner while a physical FK remains valid. [StudentCommands.cs L342](../../dotnet/src/Pencil2.Application/Students/StudentCommands.cs#L342) · [EfStudentMovementCorrectionStore.cs L164](../../dotnet/src/Pencil2.Infrastructure/Repositories/EfStudentMovementCorrectionStore.cs#L164) · [EfSectionStore.cs L34](../../dotnet/src/Pencil2.Infrastructure/Repositories/EfSectionStore.cs#L34)

## Business-key collisions

Each of the following 18 checks returned **zero duplicate groups**. The SQL returns the minimum participating row ID as the group ID and the affected row IDs. There are no rows to merge under these rules. SQLite `upper(trim(...))` here folds ASCII and trims ordinary spaces; it does not implement full Unicode identity matching. A separate check ran the application’s lookup normalizer on all **47** active section names: zero stored-normalization mismatches and zero normalized collisions within year and cycle. Use that normalizer only for the fields governed by its rules. [read-only SQL checks](pencil2-sqlite-phase-2-checks.sql) · [LookupNormalizer.cs L41](../../dotnet/src/Pencil2.Domain/Lookups/LookupNormalizer.cs#L41)

| Area | Checks returning zero groups |
|---|---|
| People and login | Active student code/year, nonblank teacher PPR/year, nonblank email, username |
| Catalog | Section normalized name/year/cycle, section code/year/cycle, subject code |
| Transfers and documents | Active non-null movement reuse, active batch/transfer letter pair, transfer event identity, certificate number/year/language |
| Attendance | Student/day/year, student/month/year/absence type, section/date/slot/year/cycle |
| Teaching and grades | Assignment scope including nullable dimensions, active section/subject across teachers, assessment identity, legacy subject identity |

The across-teacher assignment query is a policy check; co-teaching can be legitimate. The letter, transfer, student, and teacher restoration checks found no archived-to-active key collisions for the tested predicates. Recheck against the deployment snapshot immediately before introducing any uniqueness rule. If a collision appears, retain the rows, trace source and dependent records, and present the IDs and an explicit retention/merge decision to the operator.

## Storage

**1,453 pages × 4,096 bytes = 5,951,488 bytes.** The freelist contains zero pages and `auto_vacuum=0`. A file rewrite has no demonstrated space-recovery benefit. The audit and timetable JSON payloads account for **2,130,065** and **472,027** bytes respectively, excluding indexes and B-tree overhead. The 2 timetable records can therefore occupy more space than many tables combined. The database engine lacks `dbstat`, so the audit counted each B-tree and overflow page from a keyed, read-only serialized image in memory. Every page was attributed exactly once: **1,109** to tables or schema storage and **344** to indexes. Free space within used pages was not separately measured.

<details>
<summary>Physical pages by table, including attached indexes</summary>

| Table | Table pages | Index pages | File share |
|---|---:|---:|---:|
| `audit_log` | 644 | 33 | 46.6% |
| `students` | 154 | 142 | 20.4% |
| `timetable_data` | 118 | 1 | 8.2% |
| `school_identity` | 68 | 1 | 4.7% |
| `sqlite_schema` | 27 | 0 | 1.9% |
| `subject_coefficients` | 9 | 17 | 1.8% |
| `teachers` | 12 | 3 | 1.0% |
| `grades` | 1 | 13 | 1.0% |
| `teacher_aliases` | 7 | 7 | 1.0% |
| `teacher_teaching_assignments` | 1 | 8 | 0.6% |
| `exam_paper_receipts` | 1 | 7 | 0.6% |
| `sections` | 3 | 5 | 0.6% |
| `class_council_decisions` | 1 | 6 | 0.5% |
| `exam_count_rules` | 3 | 4 | 0.5% |
| `student_orientation` | 1 | 6 | 0.5% |
| `subject_weight_rules` | 3 | 3 | 0.4% |
| `absences` | 1 | 4 | 0.3% |
| `compensation_tracking` | 1 | 4 | 0.3% |
| `grade_import_batches` | 1 | 4 | 0.3% |
| `student_massar_transfers` | 4 | 1 | 0.3% |
| `teacher_cycle_affiliations` | 3 | 2 | 0.3% |
| `absence_days` | 1 | 3 | 0.3% |
| `correspondence` | 1 | 3 | 0.3% |
| `cycle_profile_assignments` | 1 | 3 | 0.3% |
| `education_subjects` | 3 | 1 | 0.3% |
| `import_batches` | 1 | 3 | 0.3% |
| `rule_change_log` | 1 | 3 | 0.3% |
| `subject_aliases` | 1 | 3 | 0.3% |
| `calculation_issuances` | 1 | 2 | 0.2% |
| `class_session_status` | 1 | 2 | 0.2% |
| `cycles` | 1 | 2 | 0.2% |
| `education_levels` | 1 | 2 | 0.2% |
| `exam_paper_receipt_events` | 1 | 2 | 0.2% |
| `fet_section_mappings` | 1 | 2 | 0.2% |
| `grade_import_changes` | 1 | 2 | 0.2% |
| `level_aliases` | 1 | 2 | 0.2% |
| `rule_cycle_policies` | 1 | 2 | 0.2% |
| `school_file_letters` | 1 | 2 | 0.2% |
| `staff_attendance` | 1 | 2 | 0.2% |
| `stage_rule_sets` | 1 | 2 | 0.2% |
| `stream_master` | 1 | 2 | 0.2% |
| `student_files` | 1 | 2 | 0.2% |
| `student_movements` | 1 | 2 | 0.2% |
| `student_profile_data` | 1 | 2 | 0.2% |
| `student_risk_snapshot` | 1 | 2 | 0.2% |
| `system_tags` | 1 | 2 | 0.2% |
| `unresolved_reference` | 1 | 2 | 0.2% |
| `user_cycle_access` | 1 | 2 | 0.2% |
| `users` | 1 | 2 | 0.2% |
| `__EFMigrationsHistory` | 1 | 1 | 0.1% |
| `cycle_profiles` | 1 | 1 | 0.1% |
| `inspectors` | 1 | 1 | 0.1% |
| `page_role_access` | 1 | 1 | 0.1% |
| `school_holidays` | 1 | 1 | 0.1% |
| `school_years` | 1 | 1 | 0.1% |
| `section_aliases` | 1 | 1 | 0.1% |
| `settings` | 1 | 1 | 0.1% |
| `teacher_profile_details` | 1 | 1 | 0.1% |
| `teacher_qualifications` | 1 | 1 | 0.1% |
| `teacher_service_history` | 1 | 1 | 0.1% |
| `work_certificates` | 1 | 1 | 0.1% |
| `__EFMigrationsLock` | 1 | 0 | 0.1% |
| `login_attempts` | 1 | 0 | 0.1% |
| `sqlite_sequence` | 1 | 0 | 0.1% |
| `support_sessions` | 1 | 0 | 0.1% |

</details>

## Query plans and indexes

Live plans used bound representative filter values and the current database statistics. The existing NavPerf database contains **2,000 students and 2,400 absences**, and ends at migration **0014**. Its roster and attendance queries used the same indexes and partial sorts as the live database. Its grade schema could not run the 0032 query.

For an equivalent-schema comparison, the audit rebuilt the captured 0032 DDL in memory using the same native provider, enforced FKs, and generated entirely synthetic data over two years, two cycles, four subjects and 160 annual sections. It seeded **6,400 students, 6,400 absence totals, 25,600 grades, 160 teachers, 160 assignments, 3,200 compensation records, 800 transfers and 400 letters**. Fixture `foreign_key_check` returned zero. `ANALYZE` ran only in memory. These are SQL shapes derived from repository queries or explicit index probes, not end-to-end UI traces. [EfStudentRepository.cs L45](../../dotnet/src/Pencil2.Infrastructure/Repositories/EfStudentRepository.cs#L45) · [EfAbsenceRepository.cs L342](../../dotnet/src/Pencil2.Infrastructure/Repositories/EfAbsenceRepository.cs#L342) · [EfGradeStore.cs L66](../../dotnet/src/Pencil2.Infrastructure/Repositories/EfGradeStore.cs#L66)

| Fixture read | Returned rows | Original median (ms) | Candidate median (ms) | Decision |
|---|---:|---:|---:|---|
| `roster` | 50 | 0.340 | 0.465 | Existing index serves the scope. Sorting disappeared but this page did not get faster. Defer. |
| `attendance` | 1600 | 10.039 | 8.258 | A scoped index replaced a full ordered index scan. Revisit when attendance grows. |
| `grade_page` | 50 | 4.097 | 0.271 | Prioritize a single partial grade-list index for both grade reads. |
| `grade_report` | 160 | 4.726 | 0.830 | The same index also searches by section and supplies the required order. |
| `transfers` | 200 | 1.386 | 1.042 | The date-leading index removed the sort. With 25 live transfers, defer adding it. |
| `file_letters` | 100 | 0.744 | 0.684 | A date-ordered index removed the sort but still scanned letters and probed transfers. Five live letters justify deferral. |

Timings are medians of seven warm reader traversals after three warmups, using bound values, the same process, and rows read through the data reader. They exclude UI materialization, file I/O, encryption and concurrent writes. The clearest observed gain was the grade page. Its candidate index is `(school_year, cycle_code, section, student_code, subject, semester) WHERE deleted_at IS NULL`. The attendance candidate is `(school_year, cycle_code, student_code, month) WHERE deleted_at IS NULL`. The roster experiment appended `full_name` after `section` in the active year/cycle index. The transfer experiment ordered by `TransferDate DESC, StudentCode` after its three scope columns. The letter experiment ordered active rows by `LetterDate DESC, Id DESC`.

**Overlapping indexes.** The narrow grade year/cycle index serves live page/report queries; the four-key grade index serves the subject/semester filter. In a separate synthetic removal trial, one longer assignment index served all three cycle-leading scopes. The assignment unique expression index served the teacher/year probe after the shorter index was removed. Swapping the grade and compensation teacher/year index order preserved exact two-key searches, but teacher-only lookups became skip-scans over `ANY(school_year)`. Two fixture years favor that plan. Keep both directions pending measurements with a longer history and write-load evidence. Test each removal individually before proposing a migration.

**FK coverage.** For 68 of 74 FKs, the child has an unfiltered index or PK beginning with all FK columns in some order. Six lacked that full unfiltered prefix: `exam_count_rules.rule_set_id`, `rule_cycle_policies.rule_set_id`, `subject_coefficients.rule_set_id`, `subject_weight_rules.rule_set_id`, `subject_aliases.cycle_code`, and `teacher_profile_details.(teacher_id,school_year)`. Partial or narrower indexes may still serve application reads. Measure the affected parent-update/delete and report paths before adding six indexes. Constrain future planner-statistics maintenance to approved application maintenance windows.

<details>
<summary>Exact EXPLAIN QUERY PLAN output for all 11 query shapes</summary>

| Query | Live | Synthetic original | Synthetic with candidate indexes |
|---|---|---|---|
| `roster` | `SEARCH students USING INDEX IX_students_school_year_cycle_code_section (school_year=? AND cycle_code=?)`<br>`USE TEMP B-TREE FOR RIGHT PART OF ORDER BY` | `SEARCH students USING INDEX IX_students_school_year_cycle_code_section (school_year=? AND cycle_code=?)`<br>`USE TEMP B-TREE FOR RIGHT PART OF ORDER BY` | `SEARCH students USING INDEX test_roster (school_year=? AND cycle_code=?)` |
| `attendance` | `SEARCH absences USING INDEX IX_absences_school_year_student_code (school_year=?)`<br>`USE TEMP B-TREE FOR RIGHT PART OF ORDER BY` | `SCAN absences USING INDEX IX_absences_student_code_month_school_year_absence_type` | `SEARCH absences USING INDEX test_att (school_year=? AND cycle_code=?)` |
| `grade_page` | `SEARCH grades USING INDEX IX_grades_school_year_cycle_code (school_year=? AND cycle_code=?)`<br>`USE TEMP B-TREE FOR ORDER BY` | `SEARCH grades USING INDEX IX_grades_school_year_cycle_code (school_year=? AND cycle_code=?)`<br>`USE TEMP B-TREE FOR ORDER BY` | `SEARCH grades USING INDEX test_grade (school_year=? AND cycle_code=?)` |
| `grade_report` | `SEARCH grades USING INDEX IX_grades_school_year_cycle_code (school_year=? AND cycle_code=?)`<br>`USE TEMP B-TREE FOR RIGHT PART OF ORDER BY` | `SEARCH grades USING INDEX IX_grades_school_year_cycle_code (school_year=? AND cycle_code=?)`<br>`USE TEMP B-TREE FOR RIGHT PART OF ORDER BY` | `SEARCH grades USING INDEX test_grade (school_year=? AND cycle_code=? AND section=?)` |
| `grade_subject` | `SEARCH grades USING INDEX IX_grades_school_year_cycle_code_subject_code_semester (school_year=? AND cycle_code=? AND subject_code=? AND semester=?)` | `SEARCH grades USING INDEX IX_grades_school_year_cycle_code_subject_code_semester (school_year=? AND cycle_code=? AND subject_code=? AND semester=?)` | `SEARCH grades USING INDEX IX_grades_school_year_cycle_code_subject_code_semester (school_year=? AND cycle_code=? AND subject_code=? AND semester=?)` |
| `assignment` | `SEARCH teacher_teaching_assignments USING INDEX IX_teacher_teaching_assignments_cycle_code_school_year_confidence_is_active (cycle_code=? AND school_year=? AND confidence=? AND is_active=?)` | `SEARCH teacher_teaching_assignments USING INDEX IX_teacher_teaching_assignments_cycle_code_school_year_confidence_is_active (cycle_code=? AND school_year=? AND confidence=? AND is_active=?)` | `SEARCH teacher_teaching_assignments USING INDEX IX_teacher_teaching_assignments_cycle_code_school_year_confidence_is_active (cycle_code=? AND school_year=? AND confidence=? AND is_active=?)` |
| `compensation` | `SEARCH compensation_tracking USING INDEX IX_compensation_tracking_teacher_id_school_year (teacher_id=? AND school_year=?)` | `SEARCH compensation_tracking USING INDEX IX_compensation_tracking_teacher_id_school_year (teacher_id=? AND school_year=?)` | `SEARCH compensation_tracking USING INDEX IX_compensation_tracking_teacher_id_school_year (teacher_id=? AND school_year=?)` |
| `grade_teacher` | `SEARCH grades USING INDEX IX_grades_teacher_id_school_year (teacher_id=? AND school_year=?)` | `SEARCH grades USING INDEX IX_grades_teacher_id_school_year (teacher_id=? AND school_year=?)` | `SEARCH grades USING INDEX IX_grades_teacher_id_school_year (teacher_id=? AND school_year=?)` |
| `assignment_teacher` | `SEARCH teacher_teaching_assignments USING INDEX ix_teacher_teaching_assignments_unique_scope (teacher_id=? AND school_year=?)` | `SEARCH teacher_teaching_assignments USING INDEX IX_teacher_teaching_assignments_teacher_id_school_year (teacher_id=? AND school_year=?)` | `SEARCH teacher_teaching_assignments USING INDEX IX_teacher_teaching_assignments_teacher_id_school_year (teacher_id=? AND school_year=?)` |
| `transfers` | `SEARCH student_massar_transfers USING INDEX IX_student_massar_transfers_SchoolYear_CycleCode_Direction_StudentCode_TransferDate (SchoolYear=? AND CycleCode=? AND Direction=?)`<br>`USE TEMP B-TREE FOR ORDER BY` | `SEARCH student_massar_transfers USING INDEX IX_student_massar_transfers_SchoolYear_CycleCode_Direction_StudentCode_TransferDate (SchoolYear=? AND CycleCode=? AND Direction=?)`<br>`USE TEMP B-TREE FOR ORDER BY` | `SEARCH student_massar_transfers USING INDEX test_transfer (SchoolYear=? AND CycleCode=? AND Direction=?)` |
| `file_letters` | `SCAN l`<br>`CORRELATED SCALAR SUBQUERY 1`<br>`SEARCH t USING INTEGER PRIMARY KEY (rowid=?)`<br>`USE TEMP B-TREE FOR ORDER BY` | `SCAN l`<br>`CORRELATED SCALAR SUBQUERY 1`<br>`SEARCH t USING INTEGER PRIMARY KEY (rowid=?)`<br>`USE TEMP B-TREE FOR ORDER BY` | `SCAN l USING INDEX test_letter`<br>`CORRELATED SCALAR SUBQUERY 1`<br>`SEARCH t USING INTEGER PRIMARY KEY (rowid=?)` |

</details>

## Security and recovery

| Check | Result and implication |
|---|---|
| Connection settings | Audit connection: FK 1, `temp_store=0` with compile option `TEMP_STORE=2` (memory default), `trusted_schema=1`, `secure_delete=1`, `cache_size=-2000`, `mmap_size=0`. The read-only key-only open returned synchronous 2 and busy timeout 0. The app’s standard connection setup on the isolated plaintext in-memory fixture returned synchronous 1, busy timeout 5000, FK 1, trusted schema 1, and secure delete 0. The code requests WAL on file-backed opens; Phase 1 verified persisted WAL. Explicitly pin any required settings across keyed and unkeyed paths and test schema compatibility. Current evidence supports memory temp storage on the shipped build. [SQLite PRAGMAs](https://www.sqlite.org/pragma.html#pragma_temp_store) · [SQLCipher design](https://www.zetetic.net/sqlcipher/design/) |
| Provider | Audit engine SQLite 3.39.2 / SQLCipher 4.5.2 community, bundled via SQLitePCLRaw 2.1.11. SHA-256 of the inspected win-x64 SQLCipher DLL: `895C0F5203352446F159D7780021B69B280DEC6347C434C7A643AD6B7D0D883B`. The vendor confirms the 4.5.2 release includes the CVE-2022-35737 fix. The upstream 3.39.4 release subsequently fixed an FTS3 issue; the inspected binary enables FTS3/4/5. No live FTS table was found. The legacy importer opens external databases, so qualify an updated supported native bundle, including its cryptographic dependency and restored-file compatibility. Exposure and exploitability were not established by version comparison. [SQLCipher 4.5.2 release](https://discuss.zetetic.net/t/sqlcipher-4-5-2-release/5502) · [SQLite release history](https://www.sqlite.org/news.html) |
| Permissions | The DB, wrapped-key file and the backup/log directories grant full control to the account owner, SYSTEM and local Administrators, plus inherited read/execute to `CodexSandboxUsers`. A sandboxed reader could not unwrap the DPAPI key in Phase 1. Review the extra group against the intended local access policy, including plaintext logs. |
| Logs and privacy | A local read-only comparison scanned 14 application log files (75,517 bytes). Zero files contained a current student code of length ≥5 or an exact full student name of length ≥6. This screen excludes short, partial, transformed and other identities. The confirmed audit-table finding above is independent of the text-log result. |
| SQL construction | EF LINQ supplies ordinary value parameters. The importer prepares parameters for values and quotes identifiers for dynamic table/column SQL. Two backup `VACUUM INTO` commands interpolate a path after doubling apostrophes. Prefer a bound path expression and test apostrophes on a disposable DB. Reviewed dynamic sites include import target, Electron reader, alias migration, lookup catalog loader, and backup service. No unescaped caller value was identified in those sites; this is a source review of those boundaries. [SqliteImportTarget.cs L395](../../dotnet/src/Pencil2.Infrastructure/Importer/SqliteImportTarget.cs#L395) · [ElectronDbImporter.cs L294](../../dotnet/src/Pencil2.Infrastructure/Importer/ElectronDbImporter.cs#L294) · [EncryptedBackupService.cs L87](../../dotnet/src/Pencil2.Infrastructure/Backup/EncryptedBackupService.cs#L87) |
| Transactions and errors | Bulk legacy import owns a transaction through commit and uses prepared commands. The unit of work reuses an ambient context/transaction when present. Year deletion runs inside that boundary. The failure classifier maps unique, FK, and invalid-data failures to UI error categories. Add pathway-specific tests for any new constraints. [SqliteImportTarget.cs L1310](../../dotnet/src/Pencil2.Infrastructure/Importer/SqliteImportTarget.cs#L1310) · [EfUnitOfWork.cs L33](../../dotnet/src/Pencil2.Infrastructure/Data/EfUnitOfWork.cs#L33) · [DbFailureClassifier.cs L67](../../dotnet/src/Pencil2.Infrastructure/Data/DbFailureClassifier.cs#L67) |
| Backup and restore | The directory contained 22 database backups. The latest inspected backup, `pencil2-backup-20261206-003425.db`, matched its manifest SHA-256, unlocked using its own wrapped key, reported migration 0032 in the manifest, passed integrity checking and had zero FK violations. Four existing encrypted-restore tests passed using the prebuilt Debug test assembly and isolated fixtures (`dotnet test --no-build --no-restore --filter FullyQualifiedName~EncryptedBackupServiceRestoreTests`). No production file swap was rehearsed. A fresh encrypted backup and copy-based migration/restore rehearsal are still required before implementation. |

## Implementation decisions for approval

1. **First release candidate:** redact letter audit payloads and consistently derive owner year/cycle for letters and profile children. Add tests for normal changes, historical corrections, and authorized reprints. Make historical audit retention a separate, explicit decision; preserve existing backups and the audit trail.
2. **Academic constraints:** confirm the primary mark scale and empty/absence semantics. Apply equivalent validation at write boundaries and in transactional EF rebuilds for grades and import undo. Add the scoped transfer FK, cycle FK and conditional uniqueness after preflight. Keep optional unmatched transfers. Include certificate scope and enum/number checks in a subsequent bounded migration.
3. **Performance:** trial the grade index on representative encrypted, file-backed historical data with concurrent writes. Rerun the saved plans, restore checks, integrity checks, and duplicate SQL. Defer the other additions and drops until the measured workload supports them.
4. **Longer-term:** verify the extra filesystem reader, rehearse a native provider update, and review staged subject unification. Retain the annual student model, EF migration history, and current column storage. Reference catalogs are populated through the startup seeder; check seed idempotency and old-catalog compatibility with each approved migration. No permanent reporting view or trigger has demonstrated a benefit here.

A Phase 3 implementation requires separate approval for the chosen fixes. Every live change requires a timestamped verified backup, a versioned and retry-safe transaction, and a rollback or restore note. An approved copy-based rehearsal should reconcile row counts, FK and uniqueness invariants, audit redaction, issued document contents and query plans before the live database is touched.
