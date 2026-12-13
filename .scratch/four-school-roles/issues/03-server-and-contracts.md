# Server and contracts

Status: ready-for-agent
Blocked by: 01, 02

Projects: `Pencil2.Server`, `Pencil2.Contracts`, `Pencil2.Application` and `Pencil2.Infrastructure`. Follow the [account rules](../spec.md#account-management).

## Work

- Authorize every directory, history and account administration request as Directeur. Enforce the shared matrix in login, middleware, page guards, class council checks and bootstrap. Include the four role slugs and Arabic labels in bootstrap. Ignore legacy page and cycle rows. Retire the cycle-assignment command and request fields.
- Apply `AbsenceLettersWrite` to parent-letter endpoints, idempotency metadata and service checks. Keep school-file routes separate. Verify the selected education cycle and session school year on academic operations.
- Support listing, creation, editing full name, username and optional email, changing role, disabling, reactivating with an explicit role, resetting passwords, ending sessions and reading account history. Update the typed client alongside request and response contracts.
- Validate sign-in identifiers consistently across both fields and all accounts. Serialize conflicting identifier changes across server instances. Return a validation error for ambiguous identifiers. Require an expected revision for edits and reject stale requests.
- Replace boolean-only reactivation with an explicit role-bearing command. Prevent enabling via the old status call. Save role and enabled state in one transaction.
- Lock and recheck the active Directeur count within the PostgreSQL transaction before demotion or disablement. Reject self-disablement. Replace reliance on the process-local semaphore.
- Enforce `MustChangePassword` at creation and reset in the server store. After a successful password change issue one usable session. Revoke sessions and record audit events in the same transaction as the relevant change. Reuse existing audit events and add missing ones for explicit sign-out. Exclude secrets from logs, history and replay data.
- Set a distinct compatible client version and enforce the minimum version at rollout.

## Acceptance

- Test every action with all four roles over HTTP, including direct requests outside the desktop. All non-Directeurs receive `FORBIDDEN` for user administration.
- Spécialiste can save and print absence letters but cannot access school-file correspondence or unrelated pages. Legacy override rows cannot change either result.
- Rejected, stale and concurrent operations leave no partial changes. Omitted roles cannot reactivate accounts. Temporary credentials cannot open normal sessions until changed.
