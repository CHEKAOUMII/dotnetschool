# UAT script + hardening gate checklist (H1–H9)

Owner walkthrough for the release candidate. Prerequisites: encrypted DB,
imported copy of the production Electron DB (source untouched), synthetic
2000-student / 100-teacher dataset available.

## H6 — UAT script (top-20 workflows)

1. First run: create admin, print recovery key, tick «key saved».
2. Log in as an imported user (scrypt) and as the new admin.
3. Students: register, edit, move section, soft-delete, restore from audit viewer.
4. Absences: daily entry, medical-certificate range incl. month boundary, weekly view.
5. Grades: enter sheet, check weighted average + mention vs Electron output.
6. Rules: switch rule set version, confirm resolver reason + audit row.
7. Timetable: import FET XML, verify H1–H4 labels (08:30–12:30 / 14:30–18:30),
   merged consecutive blocks, teacher/room/class views identical to Electron.
8. Exams: create session, assign rooms, run proctor v3, send invitations.
9. Import center: Massar students with 3 bad rows → review report → commit;
   confirm rollback message and `IMPORT_ROLLBACK` save-state on failure.
10. Reports: semester report, certificate, class list — fields complete, RTL correct.
11. Correspondence in/out totals vs Attadbir reference scenarios (±0 rows).
12. Profile/risk: risk score matches Electron for 5 sample students.
13. Teachers: CRUD, affiliation visibility, attendance day.
14. Orientation import with error contract; stage transition.
15. Dashboard KPIs load < 300 ms; charts render light + dark.
16. School-year switch with dirty page open → guard blocks; clean → reloads.
17. Backup on exit → restore on a second machine with recovery key.
18. Role test: non-admin sees no admin pages; cycle guard blocks unusable cycle.
19. Print: preview → PDF → printer for one letterhead + one landscape report.
20. Parallel-run sign-off: Electron and .NET outputs compared, diffs logged.

## H1 — Reports parity

- [ ] Every catalog document renders all required fields (ReportCatalog).
- [ ] Arabic shaping, RTL, bidi numerals verified in print + PDF.
- [ ] A4 portrait/landscape, letterhead/footer, page breaks correct.
- [ ] Layouts are original designs (no Attadbir copy).

## H2 — Performance (encrypted DB, low-end HW)

- [ ] Cold start ≤ 3 s; list page ≤ 300 ms; paging query ≤ 50 ms; memory ≤ 300 MB.
- [ ] ReadyToRun + lazy module load + splash; EXPLAIN QUERY PLAN review done.

## H3 — Accessibility

- [ ] Keyboard-only walkthrough of all screens; focus order + restore after dialogs.
- [ ] Contrast audit light/dark; screen-reader names on key controls.

## H4 — Security

- [ ] Encryption on/off matrix, recovery-key drill, wrong-key behavior, DPAPI wrap.
- [ ] No secrets/PII in logs; path-traversal tests for attachments; backup integrity.
- [ ] Audit-log tamper checks; input-validation parity with Electron contracts.

## H5/H7/H8/H9

- [ ] Installer (Velopack/MSIX decision logged), per-user install, single-instance,
      uninstall keeps data, crash logs, version display.
- [ ] Admin guide (backup/restore/recovery key/import) + developer guide done.
- [ ] Parallel-run + cutover plan signed; training notes delivered.
- [ ] Licensing: none for v1 (default) — if needed, Ed25519 offline file only.

## G3 exit

Build `-warnaserror` + tests green, UAT signed, installer + cutover plan done,
known-diffs list finalized.
