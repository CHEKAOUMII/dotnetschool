# Test suite

Status: ready-for-agent
Blocked by: 01, 02, 03, 04

## Work

Capture baseline failures and permission sets before implementation. Add focused tests alongside each ticket and complete the following checks before release. Use synthetic accounts and isolated PostgreSQL 19 databases for integration tests.

| Area | Required evidence |
|---|---|
| Authorization | Exact role sets, every account action tested as each role, rejection of unknown and internal roles, direct API and desktop behavior with conflicting legacy page rows |
| Spécialiste | Student registration, movements, access codes, support, absence editing, single and batch parent letters and print status succeed. School-file correspondence, grades, imports and settings are denied. |
| Cycles | Each role can select all supported cycles without assignments. Inactive, invalid or mismatched academic contexts and disallowed historical writes remain blocked. |
| Migration | Empty provisioning, seeded upgrade, unknown roles, login collisions, no active Directeur on populated upgrade, unchanged audit history, session revocation, migrator dry run, apply and retry |
| Account lifecycle | Optional email, duplicate full names, username and email collisions including disabled accounts, explicit reactivation role, temporary passwords, forced change, sign-out, redacted history and stable account IDs |
| Concurrency | Two independent server instances cannot disable or demote the last Directeur, claim conflicting identifiers or overwrite stale edits. Failed revocation rolls back the associated change. |
| Desktop and compatibility | Real WPF submissions and selected-account actions, correct Arabic labels, old-client rejection and matching-client sign-in |

Update old role references by intent. Preserve literal usernames, teaching records, historical evidence and negative migration fixtures. Replace removed assignment tests with full-cycle coverage while retaining unrelated academic scope tests.

## Acceptance

- Run the full .NET suite and record commands, outcomes and pre-existing failures. No new failures. Require live PostgreSQL acceptance tests to execute, with no silent skips.
- Record desktop results and evidence for [deployment](06-deploy.md). Keep real school data off synthetic staging.
