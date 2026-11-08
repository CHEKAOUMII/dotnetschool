# Unmatched-value policy record (Step 1 template)

One filled copy of this file per audited source database. It is the
step-2b input: alias population, resolve-stage behavior, and the
`unresolved_reference` worklist all derive from these decisions.

Rules:

- `map` = add an alias (or canonical row) so the value resolves;
  `quarantine` = load the entity with the reference NULL plus an
  `unresolved_reference` row (fact rows meaningless without the lookup go
  to quarantine per §4); `reject` = refuse the row with a recorded reason.
- NULL-cycle counts are reported SEPARATELY from mismatch counts
  (A2 vs A3/A7): NULL never joins and must not inflate mismatches.
- Ambiguity (one alias, two canonicals) is always `quarantine`, never a
  pick (closes first-match-wins).

## 0. Live column confirmation (from `column-confirmation.sql`)

| Table | `cycle_code` present live | Position / type / NOT NULL | A2 line kept? |
| ----- | ------------------------- | -------------------------- | ------------- |
| correspondence | ? | ? | ? |
| exams | ? | ? | ? |
| student_files | ? | ? | ? |
| student_movements | ? | ? | ? |
| student_profile_data | ? | ? | ? |
| tests | ? | ? | ? |
| students (ALTER-added?) | ? | ? | ? |
| timetable_data (ALTER-added?) | ? | ? | ? |
| support_sessions (ALTER-added?) | ? | ? | ? |

Paste the C3 `PRAGMA table_xinfo` output for the three ALTER-added tables:

```text
(paste here)
```

## 1. Per-column decisions

| # | Column (table.column) | Total | NULL/empty (A1/A6) | NULL-cycle (A2, separate) | Mismatches exact (A3/A7) | Mismatches after normalized pass | Decision | Disposition detail |
| - | --------------------- | ----- | ------------------ | ------------------------- | ------------------------ | -------------------------------- | -------- | ------------------ |
| 1 | students.section | ? | ? | n/a (blank when NULL-cycle excluded) | ? | ? | map/quarantine/reject | alias list or quarantine rule |
| 2 | students.level | ? | ? | n/a | n/a (derived end state) | ? | n/a (read-only transition) | see A5 coverage below |
| 3 | grades.subject | ? | ? | ? | ? | ? | map/quarantine/reject | ? |
| 4 | teacher_teaching_assignments.level_code | ? | ? (`''` rate) | n/a (NOT NULL) | ? | ? | map/quarantine | `''` → NULL + unresolved row |
| 5 | teacher_teaching_assignments.section | ? | ? (`''` rate) | n/a | ? | ? | map/quarantine | ? |
| 6 | teacher_teaching_assignments.subject_code | ? | ? (`''` rate) | n/a | ? | ? | map/quarantine | ? |
| 7 | subject_coefficients.subject_code | ? | n/a | n/a | ? (A7a) | ? | map/quarantine/reject | ? |
| 8 | exam_count_rules.subject_code | ? | n/a | n/a | ? (A7a) | ? | map/quarantine/reject | ? |
| 9 | subject_weight_rules.subject_code | ? | n/a | n/a | ? (A7a) | ? | map/quarantine/reject | ? |
| 10 | subject_coefficients.level_code | ? | n/a | n/a | ? (A7b, `'*'` excluded) | ? | map/quarantine/reject | ? |
| 11 | exam_count_rules.level_code | ? | n/a | n/a | ? (A7b, `'*'` excluded) | ? | map/quarantine/reject | ? |
| 12 | subject_coefficients.stream_code | ? | n/a | n/a | observed values (A7c): ? | n/a (no master yet) | map (seed stream master) | observed list attached |
| 13 | grades.section / grades.level | ? | ? (A11) | ? | n/a | n/a | FK treatment or drop | open decision evidence: A11 |

## 2. A5 level-derivation coverage (gates the §4 end state)

- DISTINCT (section, level) pairs exported: ?
- Excluded (NULL/empty section or level): ?
- Derivable by section matchers: ?
- Coverage: ? % (= derivable / (total − excluded) × 100)
- Harness output (paste `LevelDerivationCoverage` summary): ?

`students.level` stays read-only until this reads 100%.

## 3. A4 alias collisions through the new normalizer

- Raw A4 collision groups: ?
- Re-run collision groups (harness `FindAliasCollisions`): ?
- Disposition (every group mapped or quarantined, none unresolved):

| Normalized alias | Raw spellings | Canonicals | Decision | Reason |
| ---------------- | ------------- | ---------- | -------- | ------ |
| ? | ? | ? | map(data fix: split or merge)/quarantine | ? |

Acceptance: `NoUnresolvedCollisions` returns true — each group resolved
to a canonical or quarantined with policy.

## 4. Cross-cutting findings

- A8 `school_year` variants (paste distinct values per table): ?
- A9 cross-cycle student codes (paste rows): ? — disposition: ?
- A10 `name_aliases` inventory (paste rows): ? — per-type home or drop:
  - type `?` → new home table `?` / explicit drop because `?`
- A12 teacher-alias year scope: same-alias-same-teacher multi-year rows: ?;
  same-alias-multi-teacher rows: ? — decision: per-year / year-less
  (same alias + same PPR in consecutive years argues for year-less).

## 5. Sign-off

- Auditor: ? — date: ?
- Source DB copy fingerprint (file + `SELECT COUNT(*) FROM students`): ?
- Normalizer version used for the passes: ?
