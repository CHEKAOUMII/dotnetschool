# P0.3 — Source table → target entity mapping

72 tables reconstructed in `schema.final.sql` (+ `login_attempts` created at runtime
in `main/repos/users.js`). Verdicts: **KEEP** / **DROP** / **MERGE** / **RENAME**.

## KEEP (→ entity, same concept)

students, grades, absences, correspondence, teachers, teacher_absences,
teacher_aliases, teacher_cycle_affiliations, teacher_teaching_assignments,
staff_attendance, compensation_tracking, student_movements, student_files,
student_orientation, student_stage_transitions, student_profile_data,
student_risk_snapshot, exams, exam_rooms, exam_proctors, exam_attendance,
exam_invitations, exam_config_data, tests, inspectors, school_events,
support_sessions, timetable_data, stage_rule_sets, subject_coefficients,
subject_weight_rules, exam_count_rules, users, page_role_access, user_cycle_access,
user PIN/link tables (if any — confirm), settings, app_meta, institution_config,
institution_cycles, school_identity, page_visibility, education_levels,
education_subjects, sections, level_aliases, subject_aliases, name_aliases,
cycle_profiles, cycle_profile_assignments, system_logs (→ audit_log, see below).

## DROP (no counterpart)

sync_config, sync_outbox, sync_id_map, sync_pull_state, sync_quarantine,
sync_conflicts, sync_snapshots, owner_sync_config, owner_sync_outbox, licenses,
license_plans, license_activations, license_events, linked_devices, device_otp,
schema_migrations (→ `__EFMigrationsHistory`), students_new (migration scratch),
student_movements_quarantine (import-time rejects only), system_tags, system_tags_v3
(see MERGE), notifications (see note), login_attempts (see note).

- notifications: DROP table, re-implement as local in-app dispatcher (M10, §9.2-8).
- login_attempts: DROP table, re-implement lockout store in F9 (same policy).
- system_logs → MERGE into new `audit_log` (F15) for core entities; keep a
  separate lightweight app-log only if needed (decide in F2/F15).

## MERGE

- student_profile_data + student_profile_data_v2 → one `StudentProfileData`
  (v2 wins; confirm which columns are live during M5).
- system_tags + system_tags_v3 → one `SystemTag` set (v3 wins; confirm during M6).

## RENAME (concept-level, clean names)

- student_stage_transitions → `StageTransitions`; cycle_profiles →
  `CycleProfiles`; exam_count_rules → `ExamCountRules`; page_role_access →
  `PageRoleAccess`; user_cycle_access → `UserCycleAccess` (keep concepts, .NET naming).

## Key strategy

Keep integer IDs (auto-increment) to preserve FKs (§9.2-5 default). No GUIDs.
Child-owner composite FKs `(student_id, cycle_code)` verified pre-insert (F10).

## DDL features observed (schema.final.sql + schema.js)

- Composite UNIQUEs (students, student_files, profile tabs, assignments, aliases),
  partial index `idx_teachers_ppr_year … WHERE ppr IS NOT NULL` (extend with
  `DeletedAt IS NULL` per soft-delete.md), ~130 indexes total.
- Few explicit FK/CASCADE clauses — integrity is largely app-enforced; F7 must
  encode real relationships in EF configs and add repo tests proving them.
- No triggers observed in extracted DDL (verify against live `sqlite_master` during
  F10 importer work — an app-run dump is still owed; this file is reconstructed).
