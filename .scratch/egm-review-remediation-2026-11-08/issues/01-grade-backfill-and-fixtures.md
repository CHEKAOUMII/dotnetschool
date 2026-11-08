# 01 — Controlled grade metadata conversion and fixture line endings

Status: ready-for-agent
Execution: completed and parent-reviewed
Type: task
Worker: W1
Provider: antiedar5
Findings: C01, TG01
Blocked by: none

## Owned files

- dotnet/src/Pencil2.Infrastructure/Data/Grades/GradeAssessmentBackfill.cs
- dotnet/tests/Pencil2.Infrastructure.Tests/Data/GradeAssessmentBackfillTests.cs
- dotnet/tests/Pencil2.Infrastructure.Tests/Data/BulkWriteAllowlistTests.cs (only a precise, reasoned C01 exception)
- docs/dotnet-migration/decisions.md (append the narrowly scoped D-GB1 maintenance decision; preserve other text)
- .gitattributes (create/update only a scoped LF rule for the byte-pinned golden JSON fixtures)
- dotnet/fixtures/golden/*.json (line-ending normalization only; preserve semantic contents and expected manifest pins)

## Work

Follow plan.md C01. First establish the failure in a regression with a real temporary database and installed calendar snapshot/time, including historical/current candidates. Keep ordinary SaveChanges year protection untouched. Use an explicit transaction, no-tracking candidate reads where appropriate, and parameterized maintenance updates of SubjectCode/Assessment only. Preserve collision, idempotence, soft-delete and cancellation semantics. Never flush unrelated pending tracked work; do not leave tracked snapshots lying about the database. Do not modify ClosedYearBackstop/Pencil2DbContext or add GradeRecord to a general allowlist.

Read existing bulk-write/ADO allowlist policies before choosing the exact database API. Record D-GB1 and a bounded exact-file allowance only if required by the chosen API. No schema change or broad migration framework.

For TG01, stabilize LF for byte-hashed fixtures. Inspect all pinned fixture hashes rather than assuming all need rewriting. Normalize bytes only where needed; never regenerate manifest hashes or grading outputs. Do not stage files or renormalize the entire repository.

## Acceptance and verification to prepare

Extend meaningful existing backfill scenarios: guarded historical/mixed year conversion succeeds only as the maintenance path; marks/year/identity remain intact; ordinary historical edits still fail; repeated runs and collisions preserve current behavior. Exercise rollback/cancellation where the new transaction code makes it relevant. The parent runs GradeAssessmentBackfillTests, BulkWriteAllowlistTests and GoldenManifestTests.

## Comments

### Completion — 2026-11-08

Implemented C01 and TG01. Parent added transaction-before-read, caller savepoint rollback, affected-row accounting, and preserved the DbUpdateException diagnostic contract. Real database regressions and all fixture hash checks pass.

Final full-solution validation: 4,652 passed, zero failed, zero skipped. See [implementation report](../implementation-report.md), [parent review](../parent-review.md) and [test evidence](../validation/test-evidence.md). The Status field remains the repository's triage label; Execution records completion.
