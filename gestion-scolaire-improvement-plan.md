# gestion-scolaire — Improvement Plan Based on Attadbir (Rev 2)

- Date: 2026-10-11 (Rev 2; see §15)
- Target: `gestion-scolaire.db` (SQLite 3.49.1, WAL, 70 user tables)
- Reference: `AttadbirDbProf.mdb` (Access/Jet, 24 tables, main tables empty)
- Sources: `db-schema-audit-report.md` (finding IDs **F1–F24**), `schema-review-report.md`,
  and a verification pass of both live databases (counts, columns, and values checked; plan DDL smoke-tested)

> Table count note: the audit says 61 tables; `SELECT COUNT(*) FROM sqlite_master
> WHERE type='table' AND name NOT LIKE 'sqlite\_%'` returns **70** on the live file.
> Same day, same 93 tracked migrations on both sides, so this is a counting-convention
> gap (meta/infra tables), not drift. This plan uses 70.

## 1. Purpose and caveats

Attadbir is a **source of reference data and modelling patterns**, not an integrity model. Its report could not verify primary keys, foreign keys or indexes, and only 1 of 4 main files could be opened. Treat every idea below as a proposal validated against real data where marked ✅, and as needing owner confirmation where marked ❓.

Resolved since Rev 1 (verified against the live databases):

- `LL_*` columns are French labels, `LA_*` Arabic — **confirmed from values** (e.g. `LL_CYCLE = 'Enseignement Secondaire collégial'`).
- `level_aliases` is `(id, cycle_code, raw_alias, normalized_alias, level_code, source)`;
  `subject_aliases` is `(id, raw_alias, normalized_alias, subject_code, source)`.
- `teachers` is fully known (41 columns; §7.1). PPR and CIN are clean: 0 nulls, 0 dupes in 88/88 rows.
- The audit's section-match figure reproduces exactly: 821/1,776 students match `sections.raw_name` **ignoring** year, **0** matching with year.

Still inferred or unconfirmed:

- Attadbir uses one data file per school year, with parameters in a separate file *(inferred from file names; all 7 other `.mdb` files are password-locked, including the 3 dated copies — probed, not bypassed)*. Nothing in this plan depends on it.
- The `R_*` tables hold official education-sector code lists *(values look official; currency and reuse permission still need owner confirmation — Q1)*.
- Timestamp anomaly for the owner (Q5): the top-level `AttadbirDb26-27.mdb` (2.7 MB, 7/10 01:29) is *older* than its dated copies (newest 20.6 MB, 9/10 18:23) — so "compacted live file" does not fit; the top-level copy looks stale/superseded.

Two rules apply to the whole plan:

1. **Fill gaps, never overwrite.** Attadbir's Arabic labels are gappy (`la_nivens` empty 24/41, `LA_DISCIP` empty 10/54) while local `label_ar` is fully populated. Seed French labels and codes *into* gaps only.
2. **No vacuous gates.** Every gate query reports its denominator and passes only when the denominator is as expected *and* the violation count is 0. A gate over an empty table is not "clean" — it is a future import gate (the same query runs on every import).

## 2. Goals

1. Turn the unused lookup tables into real, referenced code lists (audit F9) — by **extending** them, not forking parallel ones.
2. Stop storing display labels in fact tables; store codes and join for labels.
3. Slim down `teachers` (audit F18) by separating identity, career and assignment data, starting from the existing Attadbir-shaped import payload.
4. Remove the year-rollover orphan problem at its source (audit F1, F5, F17).
5. Hold all new tables to the standard of the newer rule-engine tables: CHECKs, real FKs, indexes on FK columns, no `AUTOINCREMENT` (F19).

## 3. Phase overview

| Phase | Scope | Type | Risk | Rough effort |
|---|---|---|---|---|
| 0 | Prerequisites (F1, F2, F3, F6, F7, F11), online backup, F5-shape decision | Fixes | Low–medium | 1–2 days incl. window |
| 1 | Extend lookups, seed from Attadbir, code columns, import gates | Mostly additive | Low | 3–5 days |
| 2 | Seed current-year sections, level/section hierarchy, identity keys | Data cleanup + index | Low–medium | 1–3 days |
| 3 | Teacher model split from `source_activity_json` + career history | New tables + parse | Medium | 1–2 weeks |
| 4 | Year separation, sync-aware archiving and retention | Architecture | Medium–high | 1–2 weeks |
| 5 | Optional: teaching-service reference | Additive | Low | 2–3 days |

## 4. Phase 0 — Prerequisites (do first)

Adding foreign keys while orphans exist, or while FK enforcement is off, will fail or silently do nothing.

1. **Backup with the SQLite backup API** (primary) or `VACUUM INTO 'gestion-scolaire-backup-YYYYMMDD.db'` (also compacts — useful given F3), then test a restore. Do not rely on file copies of a live database: the `-wal` was 15 MB with the app running. Retire the stale manual `gestion-scolaire - Copy.db` (July) once the tested procedure exists.
2. **F1**: quarantine the 9 orphan `student_profile_data` rows (audit §F1 SQL — re-linking was ruled out: the orphan codes `K151010442`/`G167069388` match no current student).
3. **F2**: enable `PRAGMA foreign_keys = ON` (+ `busy_timeout = 5000`) on every connection, then confirm `PRAGMA foreign_key_check` returns 0 rows.
4. **F6**: add the missing FK indexes (audit §F6 list) so enforcement doesn't make deletes scan whole tables.
5. **F7**: `DELETE FROM settings WHERE key = 'app_auth_session';` (verified still present; users include a `developer` role — the exact tampering scenario). Forces re-login. The durable fix is code (signed sessions); schedule it, don't stop at the DELETE.
6. **F3**: `PRAGMA integrity_check; PRAGMA auto_vacuum = INCREMENTAL; VACUUM;` — reclaims ~75 MB (freelist 18,455/25,336 pages, verified). Needs the app closed and ~103 MB free.
7. **F11**: compare `SELECT name, sql FROM sqlite_master WHERE tbl_name IN ('level_aliases','subject_aliases')` and drop the confirmed exact-dupe indexes; check query plans before touching the left-prefix dupes.
8. **F5-shape decision (Q8)**: decide now whether the four composite-FK tables (`correspondence`, `student_files`, `student_movements`, `student_profile_data`) end on single-column or composite FKs — three of the four are **empty** (0 rows; profiles has 9), so rebuilding now is near-free, but rebuilding twice is pure waste.

Exit criteria: restore tested; `foreign_key_check` clean with enforcement on in the app; F5 target shape recorded.

## 5. Phase 1 — Extend lookups, seed from Attadbir (F9)

**Why.** Attadbir data tables store codes (`CD_DISCIP`, `CD_NIVENS`, `CD_FILIERE`, `CD_CYCLE`) and lookups hold the labels, with column types aligned between the two. In gestion-scolaire the lookups are well-shaped but referenced by nothing, while children store free text. Rev 1 proposed parallel `ref_*` tables; verification showed the existing tables already carry what Attadbir lacks (full Arabic labels), so **extend them** — new tables only where no lookup exists.

Observed lookup state (all verified): `education_levels` 50 rows, PK `(level_code, cycle_code)`, `label_ar` 50/50, `label_fr` 0/50, no `level_code` repeats across cycles; `education_subjects` 52 rows, PK `subject_code`, both labels 52/52; `institution_cycles` 3 rows (`primary` inactive, both secondary active; no label columns yet); `subject_aliases` codes 100% consistent with `education_subjects` (0 missing).

### 5.1 Extend the existing lookups

SQLite forbids `UNIQUE` in `ALTER TABLE ... ADD COLUMN`, so add plain columns and enforce uniqueness with partial indexes (same pattern as the existing `idx_teachers_ppr_year`).

```sql
-- education_levels verified as (level_code, cycle_code, label_ar, label_fr, sort_order, is_active).
-- label_fr already exists in both tables: fill it, don't add it.
ALTER TABLE education_levels ADD COLUMN external_code TEXT;
CREATE UNIQUE INDEX IF NOT EXISTS uidx_education_levels_external
  ON education_levels(external_code) WHERE external_code IS NOT NULL;
-- level_code values are unique across cycles (verified); this index documents that
-- rule AND allows single-column FKs to education_levels(level_code).
CREATE UNIQUE INDEX IF NOT EXISTS uidx_education_levels_code ON education_levels(level_code);

ALTER TABLE education_subjects ADD COLUMN external_code TEXT;
CREATE UNIQUE INDEX IF NOT EXISTS uidx_education_subjects_external
  ON education_subjects(external_code) WHERE external_code IS NOT NULL;

ALTER TABLE institution_cycles ADD COLUMN external_code TEXT;
ALTER TABLE institution_cycles ADD COLUMN label_fr TEXT;
ALTER TABLE institution_cycles ADD COLUMN label_ar TEXT;
CREATE UNIQUE INDEX IF NOT EXISTS uidx_institution_cycles_external
  ON institution_cycles(external_code) WHERE external_code IS NOT NULL;
CREATE UNIQUE INDEX IF NOT EXISTS uidx_institution_cycles_code ON institution_cycles(cycle_code);
```

Keep internal codes (`secondary_qualifiant`, `TCSF`, `ARABIC`, …) as-is; Attadbir/ministry codes live in `external_code`.

### 5.2 Create tables only where no lookup exists

```sql
CREATE TABLE IF NOT EXISTS ref_grade (
  code          TEXT PRIMARY KEY,
  external_code TEXT UNIQUE,
  label_fr      TEXT NOT NULL,
  label_ar      TEXT,
  is_active     INTEGER NOT NULL DEFAULT 1 CHECK(is_active IN (0,1))
) WITHOUT ROWID;
-- Same shape for: ref_status, ref_position, ref_fonction, ref_mode_affectation, ref_filiere.
```

`R_GRADE` also carries cadre/corps/category/échelle dimensions — seed the flat grade list now, add those dimensions only if Phase 3 needs them. `ref_filiere` may wait for Phase 5.

### 5.3 Seed from Attadbir exports

Export the `R_*` tables to CSV from Access, **converting from windows-1256 (or the export code page) to UTF-8 first** (e.g. `iconv`), then stage them in SQLite with explicit schemas (don't rely on `.import` inference).

| Attadbir table | Rows | Source columns | Target |
|---|---|---|---|
| `R_CYCLE` | 12 | `CD_CYCLE`, `LL_CYCLE` (+ gappy `LA_CYCLE`) | `institution_cycles` |
| `R_NIVEAUENS` | 41 | `CD_NIVENS`, `CD_CYCLE`, `LL_NIVENS`, `la_nivens` | `education_levels` |
| `R_Discip` | 54 | `CD_Discip`, `LL_DISCIP`, `LA_DISCIP` | `education_subjects` |
| `R_GRADE` | 322 | `CD_GRADE`, `LL_GRADE`, `LA_GRADE` | `ref_grade` |
| `R_Statut` | 9 | `CD_Statut`, `LL_STATUT`, `LA_STATUT` | `ref_status` |
| `R_Position` | 32 | `CD_Position`, `LL_POSITION`, `LA_POSITION` | `ref_position` |
| `R_FONCT` | 138 | `CD_Fonc`, `LL_FONC`, `LA_Fonc` | `ref_fonction` |
| `R_MODEAFFE` | 20 | `CD_MODAFFE`, `LL_MODEAFFE`, `la_MODEAFFE` | `ref_mode_affectation` |
| `R_FILIERE` | 12 | `CD_FILIERE`, `LIB_Filière`, `la_filiere` | `ref_filiere` (Phase 5) |

Explicitly **do not seed**: `R_NIVEAUENS.LC_NIVENS` + `cycle`, `R_Discip.Type`, `R_GRADE.Flag` (all NULL, verified dead); `R_CYCLE.flag` (values 1–5 on the 5A–5E training cycles — a grouping marker, not active/inactive); `R_GRADE.ECHELLE` (sparse/legacy — exclude unless the owner confirms meaning).

```sql
-- Staging + hand-built map: Attadbir code -> internal (level_code, cycle_code).
-- Known anchors: 2A -> secondary_collegial, 3A -> secondary_qualifiant (from LL_CYCLE values).
CREATE TABLE stg_level_map(attadbir_cd TEXT PRIMARY KEY, level_code TEXT NOT NULL, cycle_code TEXT NOT NULL);

-- Fill gaps only: external_code + French labels where missing. Never overwrite local labels.
UPDATE education_levels
SET external_code = (SELECT m.attadbir_cd FROM stg_level_map m
  WHERE m.level_code = education_levels.level_code AND m.cycle_code = education_levels.cycle_code)
WHERE external_code IS NULL;

UPDATE education_levels AS e
SET label_fr = (SELECT n.LL_NIVENS FROM stg_niveauens n
  JOIN stg_level_map m ON m.attadbir_cd = n.CD_NIVENS
  WHERE m.level_code = e.level_code AND m.cycle_code = e.cycle_code)
WHERE (e.label_fr IS NULL OR e.label_fr = '');

-- Arabic fallback (expect 0 rows today: local label_ar is complete — this is a guard, not a load):
UPDATE education_levels AS e
SET label_ar = (SELECT n.la_nivens FROM stg_niveauens n
  JOIN stg_level_map m ON m.attadbir_cd = n.CD_NIVENS
  WHERE m.level_code = e.level_code AND m.cycle_code = e.cycle_code)
WHERE (e.label_ar IS NULL OR e.label_ar = '')
  AND (SELECT n.la_nivens FROM stg_niveauens n
    JOIN stg_level_map m ON m.attadbir_cd = n.CD_NIVENS
    WHERE m.level_code = e.level_code AND m.cycle_code = e.cycle_code) NOT IN (NULL, '');

-- Review list (must be triaged, never guessed): Attadbir codes with no local counterpart.
SELECT n.* FROM stg_niveauens n
WHERE NOT EXISTS (SELECT 1 FROM stg_level_map m WHERE m.attadbir_cd = n.CD_NIVENS);

-- Post-import count checks (must equal the staged CSV row counts):
SELECT (SELECT COUNT(*) FROM stg_niveauens) AS niveauens;  -- expect 41
```

Same fill-gaps pattern for subjects and cycles. Before loading, confirm the lists are current and reuse is permitted (Q1).

### 5.4 Add code columns to fact tables (additive, no rebuild)

Free-text sweep (verified): `students(level, section)`, `grades(subject, level, section)`, `teachers(subject)`, plus empty tables `student_orientation(level, section)`, `support_sessions`/`exams`/`tests`/`staff_attendance`/`compensation_tracking(subject[, section])`. `absences` is already code-keyed (`student_code`) and needs no code columns. `teacher_teaching_assignments` already uses `level_code`/`subject_code` (only its `section` TEXT remains — see Phase 2).

```sql
-- A column with REFERENCES must default to NULL when FKs are on; this is satisfied.
ALTER TABLE students ADD COLUMN level_code TEXT REFERENCES education_levels(level_code);
ALTER TABLE grades   ADD COLUMN subject_code TEXT REFERENCES education_subjects(subject_code);
ALTER TABLE grades   ADD COLUMN level_code   TEXT REFERENCES education_levels(level_code);
ALTER TABLE teachers ADD COLUMN subject_code TEXT REFERENCES education_subjects(subject_code);
-- Confirm first whether teachers.subject or teachers.specialty_subject is authoritative.
ALTER TABLE student_orientation ADD COLUMN level_code TEXT REFERENCES education_levels(level_code);
ALTER TABLE support_sessions ADD COLUMN subject_code TEXT REFERENCES education_subjects(subject_code);
ALTER TABLE exams            ADD COLUMN subject_code TEXT REFERENCES education_subjects(subject_code);
ALTER TABLE tests            ADD COLUMN subject_code TEXT REFERENCES education_subjects(subject_code);
ALTER TABLE staff_attendance ADD COLUMN subject_code TEXT REFERENCES education_subjects(subject_code);
ALTER TABLE compensation_tracking ADD COLUMN subject_code TEXT REFERENCES education_subjects(subject_code);

CREATE INDEX IF NOT EXISTS idx_students_level_code ON students(level_code);
CREATE INDEX IF NOT EXISTS idx_grades_subject_code ON grades(subject_code);
CREATE INDEX IF NOT EXISTS idx_grades_level_code ON grades(level_code);
CREATE INDEX IF NOT EXISTS idx_teachers_subject_code ON teachers(subject_code);
-- ... one index per new FK column above.
```

Section wiring (`section` → `sections`) waits for Phase 2 — the current-year section rows don't exist yet. `grades`/`absences`/all the above except `students`/`teachers` are empty, so this costs nothing today; do it before the next import. Later, when free-text `subject` is retired, migrate `idx_grades_unique(student_code, subject, semester, school_year)` to key on `subject_code` (drop + recreate in a maintenance window). `idx_absences_unique` keys on no free text — no change needed.

### 5.5 Backfill through `education_levels` (cycle-scoped)

Rev 1 routed this through the alias tables — wrong: `level_aliases` holds 24 rows, **all `primary`**, matching 0 of the 8 student labels. `education_levels.label_ar` covers 5/8; one label spans both cycles, hence the cycle scope.

```sql
UPDATE students
SET level_code = (
  SELECT e.level_code FROM education_levels e
  WHERE e.label_ar = students.level AND e.cycle_code = students.cycle_code)
WHERE level_code IS NULL AND level IS NOT NULL AND level != '';

-- Leftover gate (denominator = non-empty levels; expect 1776 / 3 labels needing human mapping):
SELECT COUNT(*) AS denominator,
       SUM(level_code IS NULL) AS unmapped,
       COUNT(DISTINCT CASE WHEN level_code IS NULL THEN level END) AS distinct_unmapped_labels
FROM students WHERE level IS NOT NULL AND level != '';

-- The human-mapping worklist:
SELECT DISTINCT level, cycle_code FROM students
WHERE level_code IS NULL AND level IS NOT NULL AND level != '';
```

Extend `level_aliases`/`subject_aliases` *after* the backfill (new import spellings → existing codes), not before.

### 5.6 Import gate (must return 0 unmapped with denominator > 0)

```sql
SELECT COUNT(*) AS denominator,
       SUM(level_code IS NULL) AS unmapped
FROM students;  -- pass only if denominator > 0 AND unmapped = 0
```

Run in CI and on every import (same shape for `grades.subject_code` once graded rows exist — today that gate is a future import gate, not a pass). Only after it stays clean should you stop writing the free-text columns, and eventually stop reading them.

### 5.7 Labels from the lookup; fix the alias churn

Use `education_levels.label_ar` / `label_fr` in screens and reports. This retires alias matching over time and removes the Arabic-label vs code mismatch. Separately, fix the import upsert that rewrites `teacher_aliases` every run (`sqlite_sequence` 62,920 vs 352 rows — 178× churn); code-based joins don't help if the import keeps churning the mapping tables.

**Risk:** low. Everything in this phase is additive. Roll back by dropping the new columns/indexes/tables, or by restoring the backup.

## 6. Phase 2 — Hierarchy and identity keys

### 6.0 Seed current-year sections first (prerequisite — was missing in Rev 1)

`sections` holds 39 rows, all `2025/2026` and qualifiant-only, with `level_code` all NULL; students are all `2026/2027` across two cycles. Any join on `(raw_name, school_year)` matches **0 rows** today, so §6.1 without this step is a silent no-op. Seed first (audit F9 Stage 1; `UNIQUE(section_code, cycle_code, school_year)` confirmed, so `OR IGNORE` is safe):

```sql
INSERT OR IGNORE INTO sections(section_code, raw_name, normalized_name, cycle_code, school_year)
SELECT DISTINCT section, section, section, cycle_code, school_year
FROM students WHERE section IS NOT NULL AND section != '';

-- Seed gate: every student section resolves (22 distinct names already overlap ignoring year).
SELECT (SELECT COUNT(DISTINCT section) FROM students
        WHERE section IS NOT NULL AND section != '') AS denominator,
       (SELECT COUNT(*) FROM (
          SELECT DISTINCT s.section FROM students s
          WHERE s.section IS NOT NULL AND s.section != ''
          AND NOT EXISTS (SELECT 1 FROM sections sc
            WHERE sc.raw_name = s.section AND sc.school_year = s.school_year))) AS unresolved;
-- pass only if denominator > 0 AND unresolved = 0
```

### 6.1 Model cycle → level → section

In Attadbir, levels carry their cycle (`R_NIVEAUENS.CD_CYCLE`) and services carry their division. In gestion-scolaire, `cycle_code` sits in a composite FK although it changes during stage transitions.

```sql
-- After §6.0 and a clean §5.6 gate: derive each section's level from its students.
UPDATE sections
SET level_code = (
  SELECT MIN(s.level_code) FROM students s
  WHERE s.section = sections.raw_name AND s.school_year = sections.school_year)
WHERE level_code IS NULL;

-- Non-vacuous review gate: sections spanning more than one level need a human decision.
SELECT COUNT(*) AS denominator_2026_sections,
       SUM(level_code IS NULL) AS still_unmapped
FROM sections WHERE school_year = '2026/2027';
-- pass only if denominator > 0 AND still_unmapped = 0, then:
SELECT sc.raw_name, sc.school_year, COUNT(DISTINCT s.level_code) AS levels
FROM sections sc
JOIN students s ON s.section = sc.raw_name AND s.school_year = sc.school_year
GROUP BY sc.raw_name, sc.school_year
HAVING COUNT(DISTINCT s.level_code) > 1;
-- must return 0 rows (with the JOIN matching rows — check the denominator first)
```

Once levels belong to cycles and sections to levels, child tables need only the leaf code. This supports the audit's long-term direction for F5: a single-column parent link instead of `(id, cycle_code)` — the exact shape is decided in Phase 0 (Q8).

### 6.2 Canonical identity keys

PPR and CIN appear in both systems, so treat **PPR as the canonical staff join key**. Attadbir stores the national ID twice (`CINN` Long, `CINA` Text) with no rule for which wins; keep exactly one canonical text column for CIN in gestion-scolaire, normalized on import (trim, uppercase, no inner spaces).

```sql
-- Validation (both must return 0 rows) before creating the F8 index.
-- Verified clean today (88/88 rows, single school year — multi-year uniqueness untested):
SELECT ppr, school_year, COUNT(*) FROM teachers
WHERE ppr IS NOT NULL AND ppr != '' GROUP BY ppr, school_year HAVING COUNT(*) > 1;
SELECT cin, school_year, COUNT(*) FROM teachers
WHERE cin IS NOT NULL AND cin != '' GROUP BY cin, school_year HAVING COUNT(*) > 1;

-- Then the F8 index (matches the existing idx_teachers_ppr_year pattern):
CREATE UNIQUE INDEX IF NOT EXISTS idx_teachers_cin_year
  ON teachers(cin, school_year) WHERE cin IS NOT NULL AND cin != '';
```

**Risk:** low–medium. The section backfill needs a review step; do the single-column FK change in the same window as the F5/F8 rebuilds, with a backup and a copy-first test.

## 7. Phase 3 — Split the teacher model, starting from the existing import

**Why.** `teachers` has 41 columns (F18): identity (`ppr`, `cin`, names, birth, contact), career (`grade`, `cadre`, `echelon`, `statut`, `position`, diplomas, seniorities, dates), workload (`total_hours`, `overtime_hours`, `num_classes`, `is_surplus`), plus an Attadbir-shaped import payload (`source_function_code`, `source_assignment_mode`, `source_cycle_code`, `source_activity_json`, `scope_type`). Attadbir separates identity (`DATAIDENTIFPERSONNEL`) from assignment (`ACTIVITE`: dates, establishment, function, assignment mode, NOT NULL main-assignment flag). Do not copy Attadbir's identity table as-is: it is itself very wide and keeps only current grade/échelon dates.

### 7.1 Check what already exists (done — verified)

- `teacher_teaching_assignments` (0 rows) is an **import-review queue** (`decision_source`, `decided_by`, `confidence`), not an ACTIVITE mirror — no duplication. Decide: populate it from parsed activities as the review step, or drop it.
- `teacher_cycle_affiliations` (86 rows) covers nearly all teachers — keep as the cycle-membership record.
- All 88 teachers have `source='agent_xml'` with `source_activity_json` filled 88/88, e.g. `[{"ppr":"363797","cd_fonc":"E002","cd_etab":"10401E","cd_activites":"895002","cd_modaffe":"10","cd_cycle":"2A","dateaffect":"1989-09-16T00:00:00+00:00"}]`. **Migration starts by parsing this payload**, not by re-reading the flat columns.
- `teachers.grade`/`statut`/`position` hold French **labels** (e.g. `"PROF. DE L'ENS. SECOND. QUALIFIE 2EME GR."`, `'Titulaire'`, `'En activité'`) matching `R_*` `LL_*` values (e.g. `'Fonctionnaire de L'AREF'` = `R_Statut` code 9) — label→code mapping is viable but needs coverage gates (§7.3).

### 7.2 Parse activities, then store career as history rows

```sql
-- Staging for the parsed JSON payload (parse in the app; validate in SQL):
CREATE TABLE stg_teacher_activity(
  teacher_id   INTEGER NOT NULL REFERENCES teachers(id),
  ppr          TEXT,
  cd_fonc      TEXT,   -- validate against ref_fonction (R_FONCT, 138 rows)
  cd_etab      TEXT,
  cd_activites TEXT,
  cd_modaffe   TEXT,   -- validate against ref_mode_affectation (R_MODEAFFE, 20 rows)
  cd_cycle     TEXT,   -- 2A/3A anchors from §5.3
  dateaffect   TEXT
);

-- Coverage gates (denominator = parsed rows > 0; investigate every unmatched code):
SELECT COUNT(*) AS denominator,
       SUM(cd_fonc NOT IN (SELECT code FROM ref_fonction)) AS unknown_fonction,
       SUM(cd_modaffe NOT IN (SELECT code FROM ref_mode_affectation)) AS unknown_mode
FROM stg_teacher_activity;
```

Seed `ref_grade` (322 rows), `ref_status` (9), `ref_position` (32), `ref_fonction` (138 — its `Flag` looks like a category letter A/S/E; confirm before using), `ref_mode_affectation` (20) per §5.3; then:

```sql
-- Sketch: one row = the teacher's career state from effective_date onward.
CREATE TABLE IF NOT EXISTS teacher_career (
  id             INTEGER PRIMARY KEY,
  teacher_id     INTEGER NOT NULL REFERENCES teachers(id) ON DELETE CASCADE,
  grade_code     TEXT REFERENCES ref_grade(code),
  echelon        INTEGER CHECK(echelon IS NULL OR echelon >= 0),
  status_code    TEXT REFERENCES ref_status(code),
  position_code  TEXT REFERENCES ref_position(code),
  effective_date TEXT NOT NULL
    CHECK(effective_date GLOB '[0-9][0-9][0-9][0-9]-[0-9][0-9]-[0-9][0-9]'),
  end_date       TEXT
    CHECK(end_date IS NULL OR end_date GLOB '[0-9][0-9][0-9][0-9]-[0-9][0-9]-[0-9][0-9]'),
  source         TEXT,
  created_at     TEXT NOT NULL DEFAULT (strftime('%Y-%m-%dT%H:%M:%fZ','now')),
  UNIQUE(teacher_id, effective_date)
);
CREATE INDEX IF NOT EXISTS idx_teacher_career_teacher
  ON teacher_career(teacher_id, effective_date);
```

Dates use one ISO-8601 TEXT convention, consistent with audit F13. SQLite cannot exclude overlapping effective ranges — enforce that in the app. `teachers` currently holds a single school year, so `teacher_id` is safe for now; Phase 4 must define teacher identity across years. Wherever `source_activity_json` (or its successor) lands, give it a `CHECK(json_valid(...))` (F20) — fold into the rebuild window since SQLite can't add CHECKs via ALTER.

### 7.3 Map labels to codes behind gates, then migrate gradually

```sql
-- Example coverage gate (same shape for statut/position): every distinct teacher
-- label must resolve to exactly one ref code; denominator > 0, unmapped = 0.
SELECT COUNT(DISTINCT grade) AS denominator_labels,
       COUNT(DISTINCT CASE WHEN g.code IS NULL THEN t.grade END) AS unmapped_labels
FROM (SELECT DISTINCT grade FROM teachers) t
LEFT JOIN ref_grade g ON g.label_fr = t.grade;
```

1. Create the tables, parse activities into staging, resolve codes behind gates, then write the first career row per teacher.
2. Read from the new table in the app, while still writing to both for one release.
3. Drop the old `teachers` columns later (SQLite needs a table rebuild; do it in the F5/F8 window).

**Risk:** medium. Requires app changes and a dual-write period. Keep the old columns until the new reads are proven.

## 8. Phase 4 — Separate stable reference data from yearly data, sync-aware

**Why.** Attadbir appears to keep parameters in one file and each school year in its own file *(inferred — nothing below depends on it)*. gestion-scolaire keeps all years in one database with `school_year` columns, and year rollover orphans children (F1), churns the file (F3) and wipes history (F17). Note the current behavior this phase changes: rollover today **deletes** prior-year students (only `2026/2027` present) — retaining or archiving instead needs explicit owner sign-off (Q3).

1. Keep lookup tables (`education_*`, `institution_cycles`, `ref_*`) **year-independent**, seeded by migration and not rewritten by imports.
2. Define the rollover procedure explicitly: prior-year students retained, archived or deleted, and what happens to their profiles — and to **teacher identity** across years (§7.2).
3. **Sync gate first (Q7 — blocking).** Sync is active in production (`sync_config.enabled=1`, live Firebase project, both outboxes verified empty, so the F4 purge preconditions hold). Before purging dead `sync_id_map` rows or archiving years, confirm with the protocol owner that cleared rows need no `DEL` tombstones and that re-import counts as re-`PUT`:

```sql
-- Preconditions (all must hold), then the audit §F4 per-table purge:
SELECT COUNT(*) FROM sync_outbox;        -- expect 0
SELECT COUNT(*) FROM owner_sync_outbox;  -- expect 0
DELETE FROM sync_id_map WHERE table_name='grades'
  AND NOT EXISTS (SELECT 1 FROM grades g WHERE g.id = sync_id_map.local_id);
-- ... same shape for absences, students (expect ~97k rows purged total).
```

4. Archive closed years into a separate database file and read them with `ATTACH` for history. Purging or scoping `sync_id_map` and `pull_cursor` coverage for archived years is part of the design — archived rows must not resurrect via sync. (`sync_config.retention_days=7` covers snapshots, not year history.)
5. Replace manual dated copies (as seen in Attadbir's `AttadbirDb26-27\` folder) with the tested backup procedure from Phase 0.
6. Make `import:clear` also clean `sync_id_map` (F4) per the tombstone rule from step 3, and prefer soft-delete or archive over hard delete (F17).

**Risk:** medium–high. This changes the operating model, so decide the retention policy with the product owner before building.

## 9. Phase 5 — Optional: teaching-service reference

`R_TABSERV` (54 rows: classes, teaching hours, overtime hours by discipline, level and filière) could validate the workload columns teachers already store (`total_hours`, `overtime_hours`, `num_classes`) and feed `compensation_tracking` (currently empty — confirm workload is in scope, Q6). Verified caveats before using it:

- `CD_TYPEENS` is NULL in all 54 rows and `R_TYPEENS` is empty — drop the type dimension.
- Duplicate keys exist (e.g. `0020/2A3/1` twice with different hours) — needs a variant discriminator or source cleanup; there is no usable unique key today.
- `R_FILIERE` has duplicate labels (`Technique` under codes 3 and 7; `Originel` vs `Enseignement Originel`) — dedup decisions needed with the owner.
- `NEFSTAT10` / `CD_TSERVICE` / `CD_ACTIVITES` meanings are unknown — do not map until defined.

Only add it if workload and overtime are in scope; it needs `ref_filiere` (§5.2) as well.

## 10. What not to copy from Attadbir

| Attadbir pattern | Why to avoid |
|---|---|
| `Text(255)` on every column | No domain enforcement; use CHECKs and proper types |
| Almost no `NOT NULL` | Identity and code columns must be required |
| Birth date split into 3 integers | Allows invalid partial dates; use one ISO date |
| `CINN` + `CINA` duplicates | No authoritative representation |
| `R_CentreForm` (label only, no code) | Joins on text break on rename |
| `R_CYCLE.flag` as active/inactive | It's a training-cycle grouping marker (1–5 on 5A–5E) |
| Dead columns (`LC_NIVENS`, `cycle`, `Type`, `R_GRADE.Flag`) | All NULL; mapping them ships blanks |
| `R_FILIERE` duplicate labels | Resolve with the owner before seeding |
| Mixed-case prefixes (`LA_` vs `la_`) | Maintainability cost |

## 11. F1–F24 coverage appendix

One line per audit finding (do / defer / drop + where). Detail lives in the audit; this plan's spine stays Attadbir-driven work.

| ID | Disposition |
|---|---|
| F1 orphan profiles | **Do** in Phase 0 (quarantine; re-link ruled out) |
| F2 FK enforcement | **Do** in Phase 0 (app change + monitor) |
| F3 bloat/VACUUM | **Do** in Phase 0 |
| F4 sync-map purge | **Do** after Q7 tombstone answer (**blocking**); preconditions verified |
| F5 composite FKs | **Do** in Phase 0/2 window after Q8; near-free while tables are empty |
| F6 FK indexes | **Do** in Phase 0 |
| F7 live session row | **Do** in Phase 0 (DELETE now, signed-session code fix scheduled) |
| F8 identities | **Do**: CIN partial unique now (§6.2); `students.code NOT NULL` in rebuild window |
| F9 lookup domains | **Do** via Phases 1–2 (this plan's core) |
| F10 encryption at rest | **Defer** to a dedicated security track (SQLCipher/keychain, owner decision, Law 09-08) |
| F11 redundant indexes | **Do** in Phase 0 (exact dupes now; prefix dupes after plan check) |
| F12 free-text states | **Do** for new/changed tables; **defer** retrofit |
| F13 temporal types | **Do** convention for new columns (UTC ISO-8601 TEXT); **defer** backfill |
| F14 hours/days, grade range | **Do** in rebuild window (tables empty — cheap) |
| F15 date indexes | **Do** with Phase 0/1 (additive) |
| F16 audit gaps | **Do** additive part (`updated_at` on core tables); **defer** actor/backfill policy |
| F17 retention | **Do** via Phase 4 |
| F18 god tables | **Do** `teachers` via Phase 3; **defer** `sync_config` split (app work, out of scope) |
| F19 AUTOINCREMENT | **Do** as rule for new tables; existing instances cosmetic — **drop** |
| F20 JSON guards | **Do** `json_valid` on new/kept JSON; generated columns later if queried |
| F21 `user_cycle_access` | **Decide**: enforce or drop (0 rows; users are admin/developer/principal) |
| F22 skewed shapes | **Do** via Phases 1–2 (`level_code` backfill; review `support_sessions` default) |
| F23 mojibake default | **Do** now (one-line DDL fix, table empty) |
| F24 micro | **Do** opportunistically (WITHOUT ROWID for new small TEXT-PK tables; `logo_base64`; naming) |

Plus review-found items: `teacher_aliases` upsert churn fix (§5.7); drop-or-use decision for empty generic `name_aliases`; `idx_grades_unique` → `subject_code` migration (§5.4).

## 12. Execution order

1. Phase 0 (backup + F1 → F2 → F6 → F7 → F3 → F11, with the F5-shape decision Q8).
2. Phase 1 (additive, safe to ship early).
3. Phase 2 (§6.0 seeding first — never §6.1 alone) together with the F5/F8 rebuild window.
4. Phase 3 after Phases 1–2 are stable.
5. Phase 4 once the retention decision (Q3) and tombstone answer (Q7) exist; Phase 5 only if wanted (Q6).

## 13. Validation checklist

- [ ] Backup taken via backup API / `VACUUM INTO` and a restore tested.
- [ ] `PRAGMA foreign_key_check` returns 0 rows after every phase.
- [ ] `PRAGMA integrity_check` returns `ok`.
- [ ] Every gate reports its denominator; none passes vacuously (denominator as expected AND violations = 0).
- [ ] Import gate queries (§5.6) return 0 unmapped with denominator > 0.
- [ ] Every mapping step (levels, subjects, grades, statuts, positions, fonctions, modes) has its own coverage gate (§5.5/§7.3 shape).
- [ ] Post-import row counts match staged CSV counts (§5.3 table).
- [ ] CSV exports converted to UTF-8 before import (spot-check Arabic/French labels render).
- [ ] Every new FK column has an index.
- [ ] No new table lacks a CHECK on its state/date columns; no new `AUTOINCREMENT`.
- [ ] Seed lists reviewed against current official code lists (Q1).

## 14. Open questions

1. Are the Attadbir `R_*` code lists current and licensed for reuse, and which are the authoritative sources?
2. ✅ **Resolved.** `level_aliases` = `(id, cycle_code, raw_alias, normalized_alias, level_code, source)`; `subject_aliases` = `(id, raw_alias, normalized_alias, subject_code, source)`; `teachers` = 41 columns (§7).
3. Should prior-year students be retained, archived or deleted at rollover? (Current behavior **deletes** — only `2026/2027` present — so any change needs sign-off.)
4. Do you need to exchange staff data with Attadbir? Partial answer: PPR/CIN are clean for all 88 teachers in the single observed year; multi-year uniqueness untested. Is PPR always present and unique across years?
5. Which Attadbir file is **live** — and are the three locked databases structured like `AttadbirDbProf.mdb`? Passwords or a schema export are needed to confirm the year-per-file and Param/data split. Note the anomaly: the top-level 26-27 file (2.7 MB, 7/10) predates its dated copies (up to 20.6 MB, 9/10).
6. Is workload and overtime tracking (Phase 5) in scope? (`compensation_tracking` is empty.)
7. **(Blocking F4)** Does the sync protocol need `DEL` tombstones for cleared rows, or does re-import count as re-`PUT`? (Sync is active: `enabled=1`, live Firebase project.)
8. F5 target shape: single-column or composite FKs for the four student-child tables? Decide before the rebuild window.
9. Is the `primary` cycle in scope? (`institution_cycles.primary` is inactive while all `level_aliases` rows are primary.)

## 15. Revision history

- **Rev 2 (2026-10-11)**: verified every claim against live copies of both databases and the author's review response. Backfill rerouted from aliases to `education_levels.label_ar` (cycle-scoped); `ref_*` fork replaced by extending existing lookups; §6.0 section-seeding prerequisite added; non-vacuous-gate rule throughout; Phase 0 gains F7/F3/F11 + backup API + F5-shape decision; Phase 3 starts from `source_activity_json` with `ref_fonction`/`ref_mode_affectation`; Phase 4 made sync-aware with blocking tombstone gate; Phase 5 caveats; F1–F24 appendix; Q2 resolved; table count corrected 61 → 70.
- **Rev 1 (2026-10-11)**: initial plan from the two audit reports (unverified against live files).
