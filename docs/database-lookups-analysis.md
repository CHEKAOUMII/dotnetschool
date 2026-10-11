# Database Lookups — Analysis and Improvement Proposal

> Top finding: lookups live in two places that don't reference each other — 10+ reference tables in the legacy schema with no foreign keys pointing at them, and hardcoded C# catalogs in the new code with no EF entities — so nothing enforces them and they will drift.

Scope: reference tables (`education_levels`, `education_subjects`, `sections`, cycles, profiles, aliases, rule sets) plus the query patterns that resolve them (owner joins, section/level maps, name matching). Non-lookup hygiene found along the way moved to §6.

*File:line references match the working tree as of 2026-10-11 — not commit `c6e3300`, which predates uncommitted changes in cited files (`EfStudentRepository.cs` modified, `StudentListQuery.cs` untracked). Re-pin after a commit. Revision history: §7 Changelog.*

## Plan at a glance

| Step | Effort | Risk | Depends on |
| ---- | ------ | ---- | ---------- |
| 0 Normalizer | M | low | — |
| 1 Audit | S | none | 0 |
| 2a Plumbing | M | low | — (parallel with 1) |
| 2b Behavior | M | medium | 1 |
| 3 Enforcement | M | low | 2a, 2b |
| 4 Benchmark | S/M | low | 3 |

## Open decisions

- `cycles` master: adopt vs replace `institution_cycles` (step 2a).
- `grades.(section, level)`: same FK treatment or drop (step 1).
- `school_year` FK: go/no-go with cost check (step 3).
- Teacher aliases: per-year vs year-less, pending audit evidence (step 1).

## 1. Current state

Legacy schema (`docs/dotnet-migration/schema.final.sql`) has the lookup tables, but fact tables don't point at them:

- `students.section` / `students.level` are free TEXT (`schema.final.sql:628`), not FKs to `sections` (`:451`) or `education_levels` (`:103`).
- `grades.subject` is free TEXT (`:216`), not an FK to `education_subjects` (`:114`).
- `cycle_code` is free TEXT with no FK to `institution_cycles` (`:267`); NOT NULL in 15 tables, nullable in 7 (`correspondence`, `exams`, `student_files`, `student_movements` + quarantine, `student_profile_data`, `tests`), and absent from the reconstructed CREATE TABLE in others (ALTER-added — a live `sqlite_master` check is still owed, per `mapping.md`).
- `teacher_teaching_assignments.level_code/section/subject_code` are TEXT defaulting to `''` (`:907-909`), no FKs.

The new EF model maps none of these: `dotnet/src/Pencil2.Infrastructure/Data/Pencil2DbContext.Modules.cs:12` has only students/files/movements/absences/correspondence/identity. Instead, lookups are reimplemented as static C#:

- `dotnet/src/Pencil2.Domain/Grading/CycleCodes.cs:6` (3 constants)
- `dotnet/src/Pencil2.Domain/Grading/SubjectCatalog.cs:8` (60-entry dict)
- `dotnet/src/Pencil2.Application/Levels/QualifiantLevels.cs:14` (41 codes)
- `dotnet/src/Pencil2.Application/Levels/EducationCycles.cs:16` (regex inference)

The importer compounds this: `dotnet/src/Pencil2.Infrastructure/Importer/ImportTables.cs:11` lists names that don't exist in the real schema — `cycles` (real: `institution_cycles`), `student_cycle` (no such table), `student_profile` (real: `student_profile_data`), `teacher_affiliations` (real: `teacher_cycle_affiliations`), `staff` (no such table), `stage_rules` (real: `stage_rule_sets`), `subject_weights` (real: `subject_weight_rules`), `exam_counts` (real: `exam_count_rules`), `timetable` (real: `timetable_data`), `orientation` (real: `student_orientation`), `stage_transitions` (real: `student_stage_transitions`), `compensation` (real: `compensation_tracking`), `daily_reports` (no such table) — so real tables fall into the unknown-table reject path in `dotnet/src/Pencil2.Infrastructure/Importer/ElectronDbImporter.cs:77`. Every lookup table (`education_levels`, `education_subjects`, `sections`, all alias tables, `cycle_profiles`, `cycle_profile_assignments`) is missing from the order list entirely.

## 2. Structural problems in the lookup tables

- **Four alias designs for one concept:** `level_aliases` UNIQUE per `(cycle_code, normalized_alias)`, `subject_aliases` UNIQUE globally, `name_aliases` UNIQUE per `(entity_type, alias_normalized, school_year)` with a polymorphic `canonical_id` and no FK, `teacher_aliases` with a real FK to `teachers`. Decision: §4.
- **Mixed key strategies:** `education_levels` uses composite natural PK `(level_code, cycle_code)`; `sections` has a surrogate `id` plus UNIQUE `(section_code, cycle_code, school_year)` that nothing references; `cycle_profile_assignments` references the natural key `(cycle_code, profile_version)` while the parent also has a surrogate `id` (decided: §4 key rule).
- **Rule tables** (`subject_coefficients`, `exam_count_rules`, `subject_weight_rules`) repeat `cycle/level/stream/subject` TEXT per row with no FK to the catalogs. The `'*'` wildcard is load-bearing in the resolver (4-step/2-step fallbacks, `StageRuleResolver.cs:44-50,88`) — keep it as real sentinel rows in the catalogs so FKs and UNIQUEs hold (replacing it with NULL would reintroduce the NULL-distinct COALESCE-unique problem). The UNIQUE key including `source` is the official/custom override mechanism, not a bug: max one `official` + one `custom` row per key, custom wins at read time (`Best()`, `StageRuleResolver.cs:139-152`).
- **`sections.level_code` is nullable with no FK** (`schema.final.sql:457`). Decision: §4.
- **Type soup:** dates as DATE/TEXT/DATETIME/INTEGER-ms, booleans as INTEGER, `school_year`/`role`/`page_key`/`status` as free TEXT with CHECKs in some tables and none in others (`NormalizeYear` is trim-only, `StudentValidation.cs:54`, so format variants would silently partition data). No `school_years` or `cycles` master table.

## 3. Lookup access-pattern problems (at 2,000-row scale)

Calibration: the project's own benchmark is 2,000 students / 100 teachers (`dotnet/tools/SyntheticDb/synthetic-db.js` defaults). Full-roster load + in-memory filter + Levenshtein over 2,000 candidates is expected to be milliseconds-scale, but nothing here is benchmarked yet — only genuinely super-linear paths and measured-slow queries are worth fixing; §5 step 4 benchmarks first.

- **O(students × files) in-memory join** in `ListFilesByYearAsync` (`dotnet/src/Pencil2.Infrastructure/Repositories/EfStudentRepository.cs:453-471`) — the one path worth fixing on sight; single JOIN query.
- **Full-table load then filter in memory:** `GetByStatusAsync` loads the year roster, filters in C# (`:309`); absence stats/summaries load all absences + all students and join via dictionaries (`dotnet/src/Pencil2.Infrastructure/Repositories/EfAbsenceRepository.cs:124-185`); `ListMovementsAsync` two full scans + in-memory join (`EfStudentRepository.cs:380`). Candidates for SQL pushdown *if* the benchmark flags them.
- **Pagination after full load:** `StudentListQueryService.LoadRosterAsync` fetches the roster, then filters/sorts/pages in memory (`dotnet/src/Pencil2.Application/Students/StudentListQuery.cs:375`); section→level map is "first non-empty level wins" (`:209`) instead of the `sections` table. Fix by deriving from `sections` once the FK exists (step 3), not earlier.
- **Non-sargable search:** `SearchAsync` uses leading-`%` LIKE across an OR of three columns (`EfStudentRepository.cs:71`). Fix: indexed normalized-name column (FTS5 rejected as overkill at this scale).
- **Cycle checked in app, not SQL:** `AddMovementAsync`/`SetDocumentStatusAsync` look up the owner by `(code, year)` in any cycle, then compare in C# (`:416`). Include `cycle_code` in the WHERE once NOT NULL is enforced (step 3).
- **Name resolution is O(N) with four independent normalizers** (`NameResolver.cs:294`, `TeacherKeyResolver.cs:19`, plus `ArabicText`, `SectionNameNormalizer`) that can disagree with the DB's `normalized_*` columns. Fix: single normalizer first (step 0), then normalized columns + index; keep the fuzzy resolver as fallback over an in-memory shortlist. (Timetable group-suffix stripping in `SectionNameNormalizer` is a separate operation, out of scope for the merge.)

## 4. Policy decisions (stated explicitly)

- **`cycle_code` is NOT NULL + FK everywhere except school-wide tables.** Rationale: it separates إعدادي from التأهيلي (stage isolation). School-wide: `users` (spans cycles via `user_cycle_access`), KV stores, masters. Nullable today: `correspondence`, `exams`, `student_files`, `student_movements` (+ quarantine), `student_profile_data`, `tests`, plus ALTER-added `students`, `timetable_data`, `support_sessions` (confirm live) — each needs backfill-or-quarantine in step 1.
- **`students.level` end state: derived, not stored.** Level derives from section via the `sections` FK. Transition: keep the column read-only, derive at read time, drop after the audit shows 100% derivation. No FK on `level` itself, ever.
- **`sections.level_code` becomes NOT NULL with an FK to `education_levels`.** The section→level matchers exist only to backfill it during migration — never as a runtime substitute.
- **Key rule: natural keys for catalogs and sections, surrogate IDs elsewhere.** FKs target `education_levels(level_code, cycle_code)`, `education_subjects(subject_code)`, `sections(section_code, cycle_code, school_year)`, `stream_master(cycle_code, stream_code)`, `cycles(code)`. Surrogate `id` columns may stay for row identity/audit but no FK targets them. User-authored content (students, teachers, users, rule sets) keeps surrogate IDs. Section aliases are year-less with lookup-time resolution and no FK: UNIQUE `(cycle_code, normalized_alias)` with `section_code` as the non-key target (a 2-column key cannot reference the 3-column section UNIQUE, and including `section_code` in the UNIQUE would let one alias point at two sections). Code renames are explicit migrations — insert the new parent row, repoint the children, delete the old parent (or deferrable FKs in one transaction) — never CASCADE, consistent with model-wide `Restrict`.
- **Alias uniqueness, per entity:** `level_aliases` UNIQUE `(cycle_code, normalized_alias)` — keep; `subject_aliases` — add `cycle_code`, UNIQUE `(cycle_code, normalized_alias)`, existing global rows mapped to cycles by usage (grades + assignments per cycle; unused ones to the reviewed list); `teacher_aliases` UNIQUE `(teacher_id, school_year, alias_normalized)` — keep per-year pending audit evidence (same alias + same PPR in consecutive years argues for year-less); rollover carries forward aliases re-observed for the same teacher on re-import; new year-less `section_aliases` UNIQUE `(cycle_code, normalized_alias)` with `section_code` as target (no FK — lookup-time resolution); `name_aliases` — retire after A10 confirms every entity type has a home. All use the step-0 normalizer plus a version column. (One polymorphic table is rejected: it cannot carry a real FK.)
- **Empty is NULL:** empty or whitespace-only text becomes NULL at import, in write-path validators, and in repositories; new lookup-bound columns default NULL, never `''` (`''` is a value and violates FKs; the importer's NULL→neutral coercion must become NULL-preserving/quarantine for lookup-bound columns). Same for `sections.stream_code` when a section has no stream.
- **Resolution policy:** an alias matching two canonicals resolves to "ambiguous" and is quarantined, never picked (closes today's first-match-wins in `ResolveWithAliases`); fuzzy matches never auto-apply (set as the `NameResolver` default — zero production callers exist) — they leave the reference NULL and record raw text + suggestion in `unresolved_reference` (parallel codes like `2BACSM-1`/`2BACSM-2` score 0.875, above the 0.85 auto-hit at `NameResolver.cs:298`), and accepting one creates an alias and triggers re-resolution. Entity rows with failed lookups load with the reference NULL and an `unresolved_reference` row; fact rows meaningless without the lookup go to quarantine; NULL-cycle rows are backfilled from section/level inference or go to a reviewed list — nothing unmatched is silently rejected.
- **Unresolved references:** one `unresolved_reference` table `(entity_type, entity_row_id, column_name, raw_text, suggested_canonical, score, status, reviewed_by, reviewed_at)` — the worklist is a single query and suggestions have a destination. UNIQUE `(entity_type, entity_row_id, column_name)` with a status-preserving upsert (re-runs are contractual — never duplicate rows or resurrect reviewed rejections); withdraw rows when the owner is soft-deleted (deletes here are soft, so staleness, not dangling IDs, is the hazard). No `raw_*` columns on entity tables. (Legacy quarantined whole rows; this quarantines references, so entity rows still load.)
- **Rule precedence: custom overrides official**, already implemented (`Best()`); the `source`-in-UNIQUE schema stays. Lock with a test.
- **Seeding: startup upsert keyed by natural code, with `source` + `seed_version` columns** (`source` follows the existing `RuleSource` official/custom pattern, `RuleSource.cs:5`): INSERT missing rows; UPDATE only when incoming `seed_version` exceeds stored. Official rows are deactivate-only (`is_active`), never user-editable — users add custom rows or aliases instead; upsert skips soft-deleted rows (never auto-resurrects) and version-gated updates touch only active official rows. No fixed-ID `HasData` seeds.
- **Sentinel hygiene:** `'*'` rows in `education_levels` and `stream_master` carry an `is_wildcard` flag that lookup services, dropdowns, and cycle queries filter on; non-rule referrers (`sections` level/stream, assignment and alias `level_code`s) get `CHECK (<> '*')`. A fixed literal, so it never triggers a rebuild. Rule tables stay exempt — the resolver matches `'*'` there.

## 5. Proposal

### Step 0 — Single normalizer + Arabic corpus tests (effort M, risk low)

- Converge the name normalizers into one function used by writers, queries, and the audit harness. Test on an Arabic corpus: alef variants, taa marbuta, diacritics, tatweel, Arabic-Indic digits — plus a negative corpus of pairs that must stay distinct (`2BACSM-1`/`2BACSM-2`, teacher names differing by one letter).
- Store a normalizer version next to every normalized column so a normalizer change triggers recomputation.
- Must serve both feeds: Electron text and Attadbir (`matiere`/`classe`/`prof` per `AttadbirConceptMapping`).
- Set fuzzy-never-auto-applies as the `NameResolver` default (opt-in per caller) — zero production callers exist, so the change breaks nothing.
- Acceptance: one canonical normalizer; corpus tests green; negative corpus green; fuzzy default off; `NameResolver`, `TeacherKeyResolver`, and `SubjectCatalog` reverse lookup resolve through it.

### Step 1 — Data audit + unmatched-value policy (effort S, risk none — read-only)

- Count unmatched values per lookup-backed column *before* any FK. Starter kit (run against a source-DB copy; normalized pass via the step-0 C# harness over DISTINCT exports):
  ```sql
  -- A1. NULL/empty rate per lookup-backed column
  SELECT 'students.section', COUNT(*), SUM(section IS NULL OR TRIM(section)='') FROM students
  UNION ALL SELECT 'students.level', COUNT(*), SUM(level IS NULL OR TRIM(level)='') FROM students
  UNION ALL SELECT 'grades.subject', COUNT(*), SUM(subject IS NULL OR TRIM(subject)='') FROM grades;
  -- A2. cycle_code NULL audit (backfill-or-quarantine list for §4).
  -- students/timetable_data/support_sessions are ALTER-added: confirm columns live first.
  SELECT 'correspondence', COUNT(*) FROM correspondence WHERE cycle_code IS NULL
  UNION ALL SELECT 'exams', COUNT(*) FROM exams WHERE cycle_code IS NULL
  UNION ALL SELECT 'student_files', COUNT(*) FROM student_files WHERE cycle_code IS NULL
  UNION ALL SELECT 'student_movements', COUNT(*) FROM student_movements WHERE cycle_code IS NULL
  UNION ALL SELECT 'student_profile_data', COUNT(*) FROM student_profile_data WHERE cycle_code IS NULL
  UNION ALL SELECT 'tests', COUNT(*) FROM tests WHERE cycle_code IS NULL
  UNION ALL SELECT 'students', COUNT(*) FROM students WHERE cycle_code IS NULL
  UNION ALL SELECT 'timetable_data', COUNT(*) FROM timetable_data WHERE cycle_code IS NULL
  UNION ALL SELECT 'support_sessions', COUNT(*) FROM support_sessions WHERE cycle_code IS NULL;
  -- A3. Exact-match coverage vs sections (upper bound of mismatch; normalized pass in harness).
  -- Needs the live DB (students.cycle_code is ALTER-added). NULL-cycle rows are
  -- counted in A2, not here: NULL never joins, and must not inflate mismatches.
  SELECT s.section, s.school_year, COUNT(*) n FROM students s
  LEFT JOIN sections x ON x.section_code = s.section AND x.school_year = s.school_year AND x.cycle_code = s.cycle_code
  WHERE s.section IS NOT NULL AND TRIM(s.section) <> '' AND s.cycle_code IS NOT NULL AND x.id IS NULL
  GROUP BY 1,2 ORDER BY n DESC;
  -- A4. Alias collisions: one normalized alias, two canonicals
  -- (re-run through the step-0 normalizer: raw spellings may merge differently).
  SELECT alias_normalized, COUNT(DISTINCT teacher_id) FROM teacher_aliases
  GROUP BY 1 HAVING COUNT(DISTINCT teacher_id) > 1;
  -- A5. Level-derivation coverage (gates the §4 end state)
  -- DISTINCT (section, level) export → harness: % derivable by section matchers.
  -- A6. ''-default rate in teacher_teaching_assignments (unresolved dimensions)
  SELECT COUNT(*) total,
    SUM(level_code = '') empty_level, SUM(section = '') empty_section,
    SUM(subject_code = '') empty_subject
  FROM teacher_teaching_assignments;
  -- A7a. Rule subject codes with no catalog row (NOT EXISTS: NULL-safe even if the
  -- catalog ever holds a NULL — TEXT PKs permit it; case variants need the harness pass).
  SELECT DISTINCT c.subject_code FROM subject_coefficients c
  WHERE NOT EXISTS (SELECT 1 FROM education_subjects s WHERE s.subject_code = c.subject_code);
  SELECT DISTINCT c.subject_code FROM exam_count_rules c
  WHERE NOT EXISTS (SELECT 1 FROM education_subjects s WHERE s.subject_code = c.subject_code);
  SELECT DISTINCT c.subject_code FROM subject_weight_rules c
  WHERE NOT EXISTS (SELECT 1 FROM education_subjects s WHERE s.subject_code = c.subject_code);
  -- A7b. Rule level codes with no catalog row ('*' excluded: sentinel rows land in step 2a).
  -- (Weights has no level column, so two tables is complete coverage.)
  SELECT DISTINCT c.cycle_code, c.level_code FROM subject_coefficients c
  LEFT JOIN education_levels l ON l.level_code = c.level_code AND l.cycle_code = c.cycle_code
  WHERE c.level_code <> '*' AND l.level_code IS NULL;
  SELECT DISTINCT c.cycle_code, c.level_code FROM exam_count_rules c
  LEFT JOIN education_levels l ON l.level_code = c.level_code AND l.cycle_code = c.cycle_code
  WHERE c.level_code <> '*' AND l.level_code IS NULL;
  -- A7c. Streams: only subject_coefficients carries stream_code, and no stream master
  -- exists yet (step 2a adds one). Until then, list observed values:
  SELECT DISTINCT cycle_code, stream_code FROM subject_coefficients
  WHERE stream_code <> '*' ORDER BY 1, 2;
  -- A8. school_year format variants (human judges; NormalizeYear is trim-only).
  -- Generator: emits one line per table holding school_year; paste with UNION ALL.
  SELECT 'SELECT ''' || name || ''' tbl, school_year, COUNT(*) n FROM "' || name || '" GROUP BY school_year'
  FROM sqlite_master WHERE type = 'table' AND sql LIKE '%school_year%';
  -- A9. Student codes in more than one cycle (needs live DB: cycle_code is ALTER-added)
  SELECT code, school_year, COUNT(DISTINCT cycle_code) cycles, COUNT(*) rows
  FROM students GROUP BY code, school_year HAVING COUNT(DISTINCT cycle_code) > 1;
  -- A10. name_aliases inventory by entity type (before retiring the table:
  -- every type needs a per-entity home or an explicit drop).
  SELECT entity_type, COUNT(*) n FROM name_aliases GROUP BY 1 ORDER BY n DESC;
  ```
- Decide per column: map (alias), quarantine, or reject. Also confirm the live-`sqlite_master` column set for ALTER-added `cycle_code` (still owed per `mapping.md`).
- Acceptance: queries run on a source-DB copy; per-column policy recorded; NULL-cycle counts reported separately from mismatch counts; level-derivation coverage % reported; A4, re-run through the new normalizer, shows no unresolved collisions (each resolved to a canonical or quarantined with policy).

### Step 2a — Plumbing: entities, seeds, importer mechanics (effort M, risk low; parallel with step 1)

- Map lookups in EF, read-model first: `Cycle`, `EducationLevel`, `EducationSubject`, `Section`, per-entity `Alias` tables (level, subject, teacher, section), `CycleProfile(+Assignment)`, `RuleSet` + rows. C# catalogs become the seed source, the DB the runtime source.
- Decide the `cycles` master: adopt vs replace `institution_cycles` (step 3's FKs target `cycles(code)`).
- Seed via startup upsert per §4 (`source` + `seed_version`), including `'*'` sentinel rows for level/stream.
- Add a small stream master keyed `(cycle_code, stream_code)` with a `'*'` sentinel, so rule `stream_code` has an FK target in step 3 (sections-derived sets can't carry the sentinel or cover streamless years).
- Fix `ImportTables` to the real names in parent-before-child order, including all lookup tables (§1).
- Switch `SqliteImportTarget` from `INSERT OR REPLACE` to `INSERT … ON CONFLICT DO UPDATE`: REPLACE deletes the conflicting parent row first and fails under FK `Restrict` once children exist (proven on the pinned stack: CONSTRAINT vs DONE for NO ACTION). Required before FKs because idempotent re-runs into a populated DB are contractual (`IElectronDbImporter.cs:47`).
- Acceptance: lookup entities queryable; seed upsert idempotent (re-run changes nothing); drift test green — every `OrderedTables` entry exists in the target model, every live-source table is ordered or DROP-listed.

### Step 2b — Behavior: aliases, resolve, report, worklist (effort M, risk medium; needs step-1 policy)

- Migrate alias data: populate the alias tables from legacy alias rows plus step-1 policy resolutions; backfill `sections.level_code` via matchers (data only — the NOT NULL + FK lands in step 3).
- Add a resolve stage inside the importer: after lookups/sections/aliases load, before child rows — exact → alias → normalized auto-apply (wiring the existing `NameResolver` pipeline); fuzzy never auto-applies (per §4). Every hit logged in the mapping report, unmatched values handled per the §4 resolution policy.
- Add the `unresolved_reference` table per §4, with a worklist UI, a re-resolve action, and a visible unresolved count (NULL-section students fall out of section listings, so silent accumulation would corrupt counts).
- Emit a raw→resolved mapping report (raw value → resolved code → rule applied) for human sign-off, and keep original text as provenance on rejects/unmatched values (extend the `ImportReject`/coercion pattern — counts and checksums alone can't catch a wrong mapping).
- Acceptance: alias tables populated per step-1 policy; all text values resolved per policy; resolve stage and unresolved worklist exercised in dry-run; import emits the mapping report; re-run leaves `unresolved_reference` unchanged with reviewed statuses preserved.

### Step 3 — Enforcement: constraints, NOT NULL, indexes (effort M, risk low — fresh-schema case)

- Case statement: nothing is deployed yet and the plan is to regenerate `0001_Baseline` as modules land (`status.md:29-31`), so FKs go into the initial schema — no rebuild migrations needed pre-ship. (Post-ship, the same changes would be rebuild migrations; SQLite cannot `ADD CONSTRAINT`.)
- Add FKs with `Restrict` (matches `ApplyRestrictDeleteBehavior`) from `students.section`, `grades.subject` and assignments to the lookups, and `cycle_code` to the new `cycles` master (full list: the FK matrix below); enforce the §4 `cycle_code` NOT NULL policy, the §4 alias UNIQUE scopes, and NOT NULL on backfilled `sections.level_code`. Land cycle FKs first and `school_year` last — no `school_years` table exists (new + backfill) and no rollover path exists (`SchoolYearService` is settings plus an in-memory list), so confirm it earns its cost against write-time normalization before building it.
- Map every natural parent key as an EF alternate key (SQLite reports a parent-key mismatch only on first write, not at DDL time); add a test exercising every FK in the matrix plus `PRAGMA foreign_key_check`. Mixed-nullability composite FKs are proven working on EF 10 — keep the explicit `IsRequired(false)` + `Restrict`.
- Deduplicate indexes; add composites the queries use: `(school_year, cycle_code, section)`, `(school_year, cycle_code, status)`, `(school_year, student_code)`.
- Derive `level` from `sections` at read time; freeze `students.level` writes.
- Acceptance: FKs + NOT NULL in the regenerated baseline; FK-matrix test green with empty `PRAGMA foreign_key_check`; aggregate parity (counts and sums per year/cycle/section) matches the source.

#### FK matrix (child → parent; all `Restrict`, NULL child columns skip via SIMPLE)

```
students.(section, cycle_code, school_year)            → sections(section_code, cycle_code, school_year)
students.cycle_code                                    → cycles(code)
*.school_year — every table carrying the column     → school_years(year)                    [LAST]
grades.subject                                         → education_subjects(subject_code)
grades.cycle_code                                      → cycles(code)
grades.(section, level)                                → open: same treatment or drop (step 1)
teacher_teaching_assignments.teacher_id                → teachers(id)                          [exists]
teacher_teaching_assignments.(level_code, cycle_code)  → education_levels(level_code, cycle_code)
teacher_teaching_assignments.subject_code              → education_subjects(subject_code)
teacher_teaching_assignments.(section, cycle_code, school_year) → sections(section_code, cycle_code, school_year)
teacher_teaching_assignments.cycle_code                → cycles(code)
teacher_cycle_affiliations.teacher_id                  → teachers(id)                          [exists]
teacher_cycle_affiliations.cycle_code                  → cycles(code)
subject_coefficients.rule_set_id                       → stage_rule_sets(id)                   [exists]
subject_coefficients.(level_code, cycle_code)          → education_levels                      [needs '*' row per cycle]
subject_coefficients.(stream_code, cycle_code)         → stream_master
subject_coefficients.subject_code                      → education_subjects
subject_coefficients.cycle_code                        → cycles(code)
exam_count_rules.rule_set_id                           → stage_rule_sets(id)                   [exists]
exam_count_rules.(level_code, cycle_code)              → education_levels
exam_count_rules.subject_code                          → education_subjects
exam_count_rules.cycle_code                            → cycles(code)
subject_weight_rules.rule_set_id                       → stage_rule_sets(id)                   [exists]
subject_weight_rules.subject_code                      → education_subjects
subject_weight_rules.cycle_code                        → cycles(code)
sections.level_code + sections.cycle_code              → education_levels(level_code, cycle_code)
sections.(stream_code, cycle_code)                     → stream_master
sections.cycle_code                                    → cycles(code)
level_aliases.(level_code, cycle_code)                 → education_levels
subject_aliases.subject_code                           → education_subjects
subject_aliases.cycle_code                             → cycles(code)
teacher_aliases.teacher_id                             → teachers(id)                          [exists]
section_aliases                                        → NO FK (year-less; lookup-time resolution)
cycle_profile_assignments.(cycle_code, profile_version)→ cycle_profiles                        [exists]
cycle_profile_assignments.rule_set_id                  → stage_rule_sets(id)                   [exists]
user_cycle_access.user_id                              → users(id)                             [exists]
user_cycle_access.cycle_code                           → cycles(code)
```

Notes: `cycles(code)` is a new master — adopt vs replace `institution_cycles`, decide in step 2a. Non-lookup FKs unchanged: `student_files`/`student_movements` → `students` already exist in EF; absences/correspondence stay app-enforced (key-type mismatch).

### Step 4 — Benchmark, then fix only measured-slow queries (effort S/M, risk low)

- Seed at 1× and 5× the synthetic default (2,000/100) on SQLCipher via the existing test harness (hosts already force the SQLCipher provider, e.g. `TestHost.cs:16`) and time: roster load, `GetByStatus`, absence stats, bulk upserts, name search.
- Fix list, in order: `ListFilesByYear` JOIN (do regardless); then whatever measures slow — SQL pushdown, `AsNoTracking`, column projection (extend `CodeIndexEntry`), compiled queries for `GetByCode`/owner resolution, `IMemoryCache` for the rule payload keyed by rule-set revision with invalidation. (Writes are already single-transaction; the remaining N+1 is reads.)
- Explicitly dropped: FTS5, CHECK-from-constants (redundant once FKs to masters exist; CHECK changes also force rebuilds), SQL-side rule resolution (the pure in-memory `RuleSetPayload` resolver stays), fixed-ID `HasData` seeds.

## 6. Related hygiene (not lookups — separate list)

- Index dedupe (~130 indexes per `mapping.md`, with verbatim duplicates: `idx_students_year` ×3, `idx_system_tags_date` ×4, `idx_grades_unique` ×2, notifications indexes ×2).
- Date/boolean type standardization (DATE/TEXT/DATETIME/INTEGER-ms → UTC TEXT via `UtcTextValueConverter`).
- KV-table consolidation (`settings` / `school_identity` / `app_meta`).
- Bulk-write N+1 reads (writes already single-transaction; reads remain — covered by step-4 benchmark).

## 7. Changelog

- **v8 (2026-10-11)** — review round 7: sentinel hygiene (`is_wildcard` + CHECK), teacher-alias scope with audit tiebreak, acceptance completions, plan-at-a-glance and open-decisions, working-tree pin.
- **v7 (2026-10-11)** — review round 6: section-alias contradiction fixed (UNIQUE `(cycle_code, normalized_alias)`, no FK), empty-is-NULL rule, rename procedure corrected, alternate-key + FK-matrix test, `unresolved_reference` idempotency and soft-delete lifecycle, `cycles` decision in step 2a, `school_year` matrix scope.
- **v6 (2026-10-11)** — review round 5: natural-key rule decided (year-less aliases without FK), fuzzy-never-applies as the `NameResolver` default + negative corpus, `unresolved_reference` replaces `raw_*`, step 2 split into plumbing/behavior, step-3 leftovers cleaned, FK matrix added.
- **v5 (2026-10-11)** — review round 4: fuzzy-never-auto-applies + unresolved loop, step 2/3 re-split (alias tables and data migration move to step 2; step 3 is constraints/NOT NULL/indexes), stream master decided, A7 coverage clarified, pin corrected to working tree.
- **v4 (2026-10-11)** — review round 3: resolve stage inside the importer + §4 resolution policy (`raw_*` columns, ambiguous→quarantine), section aliases + A10 inventory, A4 column fix (`alias_normalized`), A7 as NOT EXISTS extended to all rule tables + stream-catalog decision, generated A8, A4 acceptance criterion, cycle-FKs-first/`school_year`-last ordering.
- **v3 (2026-10-11)** — review round 2: A2 extended (ALTER-added tables), A3 excludes NULL-cycle rows, new audits A6–A9, fresh-schema case stated, semantic parity (mapping report + provenance + aggregate checks), seeding `source` + `seed_version`, sections level-link and alias-scope decisions, acceptance criteria incl. `ImportTables` drift test, benchmark pinned to the SQLCipher harness; verification section folded here.
- **v2.1 (2026-10-11)** — guard pass: 5 fixes (REPLACE wording, citation precision, index provenance, calibration honesty, A3 live-DB note).
- **v2 (2026-10-11)** — review round 1: reordered (normalizer + audit before FKs); evidence: scale 2,000/100 confirmed as the synthetic default, variable limit 32,766 proven at runtime (SQLite 3.39.2 / SQLCipher 4.5.2, probe in `/tmp/sqliteprobe`), FK enforcement on every connection confirmed (`SqlitePragmaInterceptor`), `INSERT OR REPLACE` vs `Restrict` found, `source`-in-UNIQUE kept as the override mechanism, in-memory rule resolution kept, bulk single-transaction confirmed, level derivation found not-total, Attadbir confirmed as second feed.
- **v1 (2026-10-11)** — original report.
