# P0.4 + P0.18 — Soft-delete impact & table classification

Sources: `DELETE FROM <table>` in `main/repos/*.js`, UNIQUE constraints in
`main/db/schema.js`, table list from `schema.final.sql` (72 tables).

## Delete classification

**core** = soft delete (`DeletedAt`) + audit log. **ref** = soft delete, no audit.
**transient** = hard delete stays. **drop** = table not ported.

| Table | Hard deletes today | Class | UNIQUE needing partial index |
|---|---|---|---|
| students | 2 (delete, deleteByYear) | **core** | UNIQUE(code, school_year) → partial WHERE DeletedAt IS NULL |
| grades | 2 (deleteBySemester/Year) | **core** | per-student/semester upsert key → partial |
| absences | 3 | **core** | upsert key (student,year,cycle,date?) → partial |
| student_movements | via repo? | **core** | - |
| correspondence | - | **core** | - |
| student_files | - (upsert) | **core** | UNIQUE(student_id, doc_key, school_year) → partial |
| student_profile_data(_v2) | - | **core** | UNIQUE(student_code, tab_key, school_year) → partial |
| student_risk_snapshot | - | **core** | - |
| student_orientation | 2 | **core** | - |
| student_stage_transitions | - | **core** | - |
| teachers | 2 | **core** | idx_teachers_ppr_year partial already (WHERE ppr IS NOT NULL) → extend with DeletedAt |
| teacher_absences | 2 | **core** | - |
| teacher_cycle_affiliations | 1 | **core** | - |
| teacher_teaching_assignments | 1 | **core** | UNIQUE(teacher_id, school_year, cycle_code, level_code, section, subject_code) → partial |
| staff_attendance | 1 | **core** | uidx_staff_attendance_absence/late → partial |
| compensation_tracking | - | **core** | - |
| exams, exam_rooms, exam_proctors, exam_attendance, exam_invitations, exam_config_data, tests | 4+2+1+1+1+1 | **core** | - |
| inspectors | 1 | **core** | - |
| school_events | 2 | ref | - |
| support_sessions | 1 | ref | - |
| system_tags(_v3) | 4 | ref | - |
| notifications | (deleteOld = retention) | transient | - (retention purge stays hard) |
| system_logs | - | transient (audit_log replaces) | - |
| timetable_data | 1 | ref | - |
| stage_rule_sets, subject_coefficients, subject_weight_rules, exam_count_rules | 2+2+2 | ref (versioned; resetToOfficial) | - |
| users, page_role_access, user_cycle_access | 1 (page_role_access) | **core** (users: disable, never delete) | users.email UNIQUE → partial; firebase_uid unique → drop |
| settings, app_meta, institution_config, institution_cycles, school_identity, page_visibility | 1 (settings) | ref (singleton rows; no delete) | - |
| education_levels, education_subjects, sections, level_aliases, subject_aliases, teacher_aliases, name_aliases, cycle_profiles, cycle_profile_assignments | 1 (teacher_aliases) | ref | UNIQUE(cycle_code, normalized_alias) etc → partial |
| login_attempts (runtime-created in repos/users.js) | 2 | transient | - |
| sync_*, owner_sync_*, licenses, license_*, linked_devices, device_otp, schema_migrations, students_new, student_movements_quarantine, sync_conflicts, sync_snapshots | - | **drop** | - |

## Behavioral changes to record in `decisions.md`

1. Re-creating a deleted student code/school_year becomes allowed (partial unique) — was
   blocked by hard UNIQUE. Same for teacher PPR/year, file doc keys, profile tabs.
2. `deleteByYear`/`deleteBySemester` bulk deletes become bulk soft-deletes (audit: one row
   per entity or one bulk row? — decide in slice; recommend one row per entity for restore).
3. `notifications.deleteOld` and `login_attempts` purges stay hard deletes (retention).
4. Users: `users:disable` exists — keep disable; `users:add` only; no user delete.
5. FK cascades: audit which FKs use CASCADE today (schema.final.sql has few explicit FKs —
   most integrity is app-enforced; verify during F7 and encode as EF relationships).
