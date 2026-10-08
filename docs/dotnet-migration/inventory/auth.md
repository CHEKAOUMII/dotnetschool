# P0.7 — Auth & permissions inventory

Sources: `main/auth/*.js`, `main/ipc/auth.js`, `main/auth/permissions.js`,
`js/shared/auth-session.js`, `js/shared/role-session-guard.js`.

## Password hashing (verified)

`main/auth/password.js`: `hashPassword` uses
`crypto.scryptSync(plain, salt, 64, { N: 16384, r: 8, p: 1 })`, 16-byte random salt
(hex), stored format `scrypt$<saltHex>$<hashHex>`. `verifyPassword` parses 3 parts.
`generateRandomPassword`: 8 hex + symbol + 4 hex (13 chars) for seed/reset.
F9 must verify this exact format and rehash-on-login to Argon2id (default §9.2-14).

## Session model

- `gsl_auth_session_v1` in localStorage (10 refs — most-used key); in-memory session
  main-side (`session-policy.js`); lock/unlock with password + PIN (`auth:lockSession`,
  `auth:setupPin/verifyPin/removePin`, `getPinStatus`).
- Lockout policy: `lockout-policy.js` + `login_attempts` table (created at runtime in
  `main/repos/users.js`); `tests/auth-lockout-policy.test.js`,
  `tests/auth-session-policy.test.js` are behavior specs.
- Link requests (device/link flow): `auth:listLinkRequests/submitLinkRequest/
  resolveLinkRequest` — review whether to keep in v1 (smells like licensing-adjacent).
- Cycle context: `active-cycle-context.js`, `resolve-cycle.js`, `LAST_USABLE_CYCLE`
  guard; `user_cycle_access` table; `cycleAccess:*` channels; error contract
  `js/shared/errors/cycle-access-error-contract.js`.

## Roles (10 stored + developer)

`ALLOWED_ROLES` (`permissions.js:12`): admin, principal, supervisor,
external-guardian, internal-guardian, admin-assistant, educational-specialist,
social-specialist, teacher, viewer. Aliases: director→principal, staff→principal.
`developer` bypasses everything, never stored.

## Role → page matrix (from PAGE_PERMISSIONS; ALL_STAFF = all 10 stored roles)

| Page group | Roles |
|---|---|
| index, students-list, students-files, student-profile-prototype, absence-students/weekly/analytics, teachers-*, staff-*, timetable-*, exams-* (except papers), inspectors, reports-*, analytics | ALL_STAFF |
| students-register/movement/status, absence-correspondence | principal, supervisor, external-guardian, admin-assistant (+internal-guardian for correspondence) |
| students-orientation | above + educational-specialist, viewer |
| student-support | + internal-guardian, educational-specialist, social-specialist, viewer |
| grades-sheets/results, results-hub, reports-semester | principal, supervisor, external-guardian, educational-specialist, teacher, viewer |
| exam-papers | [] (admin + developer only) |
| settings-defaults/users/license, app-admin | admin/developer via `*-guard.js` scripts |

Port exactly into F5 page registry + Application-layer guards (never UI-only).
`page_role_access` table + `user_cycle_access` are the runtime overrides.
