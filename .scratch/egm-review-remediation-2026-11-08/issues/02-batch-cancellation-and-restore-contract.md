# 02 — Active batch cancellation and accurate audit restore contract

Status: ready-for-agent
Execution: completed and parent-reviewed
Type: task
Worker: W2
Provider: antiedar5
Findings: C02, C05
Blocked by: none

## Owned files

- dotnet/src/Pencil2.App/ImportCenter/ImportCenterViewModel.Batch.cs
- dotnet/tests/Pencil2.App.Tests/ImportCenter/ImportCenterBatchTests.cs
- dotnet/src/Pencil2.Infrastructure/Audit/AuditReader.cs (C05 documentation only)

## Work

Pass the linked batch cancellation token to the active pipeline commit. Follow the exact cancellation policy in plan.md: cancel the uncommitted active file and later files, keep earlier committed files. Check notice/results handling so cancellation after partial success is represented honestly. Preserve preview ownership, replay protections and existing results. No pipeline API redesign or changes outside ownership.

Add one controlled regression at the existing pipeline/real test-host boundary: commit one file, block the next during cancellable work, invoke CancelBatchCommand, verify no writes from that active file or later files while the first remains. Avoid sleeps or timing races; use completion signals/controlled boundaries already supported by the test helpers. Preserve the existing after-commit cancellation test. If the existing hook runs too late to prove rollback, add a small explicit test-only committer/validator seam in this test file rather than pretending the same test proves in-flight cancellation.

C05 is a contract correction: update the misleading AuditReader comment/documentation to state single-column string/numeric-key support and false for unsupported composite keys. Do not add composite-key restoration, alter its implementation, or add a test that only mirrors the guard.

## Acceptance and verification to prepare

ImportCenterBatchTests must cover active cancellation and preservation of prior results. Parent runs those and the relevant pipeline cancellation/rollback suites. The restore documentation must match the existing source.

## Comments

### Completion — 2026-11-08

Implemented C02 and C05. Parent replaced fake rollback assertions with persisted repository checks inside the production unit of work, and verified successful retry after cancellation. Restore changes document the existing single-column-key contract; composite keys remain unsupported.

Final full-solution validation: 4,652 passed, zero failed, zero skipped. See [implementation report](../implementation-report.md), [parent review](../parent-review.md) and [test evidence](../validation/test-evidence.md). The Status field remains the repository's triage label; Execution records completion.
