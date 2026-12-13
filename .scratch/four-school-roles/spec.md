# Four school roles and user management

Decision record: [ADR 0004](../../docs/adr/0004-four-school-roles.md).

Start implementation with the [agent handoff](implementation-plan.md) and [expected permission sets](expected-permissions.json).

## Account management

Only the Directeur can open **إدارة المستخدمين**, list accounts, read account history or perform account administration. Each account has one role. The searchable directory shows full name, username, optional email, Arabic role label, status, password-change requirement and last login.

- Require full name, username, role and temporary password on creation. Email is optional. Keep `users.name` as the login username and store full name separately. Existing accounts retain their usernames and use the username as their initial display name. Full names may repeat.
- Trim input and store a blank email as null. Preserve sign-in by username or supplied email. Use the same case-insensitive matching for login, creation and editing. Reserve both identifiers across accounts, including disabled ones. Reject collisions between one account's username and another's email, even on concurrent saves.
- Provide actions to create, edit account information, change role, reset password, disable, reactivate, sign out all sessions and view account history. Confirm sensitive changes with the selected account's identity. Refresh the directory after success. Preserve account IDs and audit history.
- Creation and password reset set `MustChangePassword` on the server. Restrict initial access to the password change flow until it succeeds. Use the session returned after the change. Never include credentials or session tokens in the directory, logs or history.
- Reject self-disablement and any operation that would leave no active Directeur. Protect the count and write in a single PostgreSQL transaction across server instances. Reject stale edits and ask the Directeur to reload.
- Reactivation requires a role explicitly supplied by the Directeur. Apply the role and enabled state together. A stored placeholder cannot authorize an account on its own.
- Revoke sessions on role change, disablement, password reset and explicit sign-out. Commit revocation and audit with the change. Record actor, affected user, action and time. Reuse existing audit events.

## Permission matrix

The shared matrix determines page access and operation permissions. A hidden menu alone does not enforce access. Reject unknown roles, retired aliases and `developer` in persisted accounts, login and user administration. Only `directeur` receives `UserAdmin`.

| Role | Page and action policy |
|---|---|
| `directeur` | All pages and capabilities |
| `censeur` | Preserve the pre-change `supervisor` matrix |
| `surveillant` | Use the pre-change `external-guardian` matrix for both former guardian roles |
| `specialiste` | Only the pages and actions below |

Capture the two baseline sets in tests before replacing the [existing matrix](../../dotnet/src/Pencil2.Application/Auth/RoleCapabilities.cs). Preserve the Censeur's class council and orientation approvals. The Surveillant can review class councils but cannot approve them or approve orientation.

### Spécialiste

| Area | Allowed page IDs |
|---|---|
| Home | `index` |
| تدبير التلاميذ | `students-list`, `students-files`, `students-register`, `students-movement`, `students-arrivals`, `students-departures`, `students-status`, `students-access-codes`, `student-profile-prototype`, `student-support` |
| تدبير الغياب | `absence-daily`, `absence-weekly`, `absence-students`, `absence-correspondence`, `absence-analytics` |

Grant `StudentsWrite`, `StudentFilesWrite`, `ProfileWrite`, `AbsencesWrite` and a dedicated `AbsenceLettersWrite` for creating, editing and marking parent letters as printed, individually or in batches. Give existing correspondence writers the new permission where they retain parent-letter access. Keep general `CorrespondenceWrite` and school-file requests, dispatch and receipt unavailable to Spécialiste. Deny all other pages and writes, including grades, imports and administration.

### Education cycles and overrides

All roles can select all supported education cycles without assignments. Remove the per-user cycle command and fields. Continue validating the selected cycle and session school year on academic requests. No account gains cross-cycle data in a single request.

The fixed matrix replaces `page_role_access` throughout the server, bootstrap response, desktop and caches. Retain old rows as inactive historical data alongside `user_cycle_access` for this release. Neither table grants or restricts access. Report effective permission changes before deployment, including removed restrictions. No per-user or per-page permission editor.

## Data migration

| Old role | New role | Account state |
|---|---|---|
| `admin`, `principal`, legacy `director` and `staff` | `directeur` | Preserve |
| `supervisor` | `censeur` | Preserve |
| `external-guardian`, `internal-guardian` | `surveillant` | Preserve |
| `educational-specialist`, `social-specialist` | `specialiste` | Preserve |
| `teacher`, `admin-assistant`, `viewer` | `specialiste` as a placeholder | Force disabled |

Validate the mapping before any changes. Flag legacy `staff` and all accounts gaining management rights for review. Stop on unknown roles, ambiguous login identifiers or a populated database with no resulting active Directeur. Allow an empty database to migrate before provisioning its first Directeur. Never create a default credential or automatically enable an account.

Preserve existing password hashes, password-change flags and audit records. Revoke all server sessions at cutover. Stage-rule review tokens hold a transient roles hash. Discard pending reviews at restart and leave published rule packages unchanged.

## Tickets

1. [Role catalog and permission matrix](issues/01-role-catalog-and-matrix.md)
2. [Data migration](issues/02-data-migration.md)
3. [Server and contracts](issues/03-server-and-contracts.md)
4. [Desktop user management](issues/04-desktop-user-management.md)
5. [Test suite](issues/05-test-suite.md)
6. [Deployment and recovery](issues/06-deploy.md)
