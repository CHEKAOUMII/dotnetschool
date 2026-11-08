# 03 — Preserve ID-only absences and compensation audit cycle

Status: ready-for-agent
Execution: completed and parent-reviewed
Type: task
Worker: W3
Provider: chakaoumi
Findings: C03, C06
Blocked by: none

## Owned files

- dotnet/src/Pencil2.Application/Staff/DailyReportService.cs
- dotnet/src/Pencil2.Domain/Teachers/StaffOperations.cs (CompensationSession cycle marker only)
- dotnet/src/Pencil2.App/Services/AppComposition.cs (only DailyReportService wiring if necessary)
- dotnet/tests/Pencil2.Application.Tests/Staff/DailyReportServiceTests.cs
- dotnet/tests/Pencil2.Infrastructure.Tests/Repositories/StaffAttendanceMutationIntegrationTests.cs
- dotnet/tests/Pencil2.Infrastructure.Tests/Repositories/StaffAttendanceAndCompensationIntegrationTests.cs
- dotnet/tests/Pencil2.Infrastructure.Tests/Data/AuditIdentityTests.cs (if a more appropriate existing audit fixture)
- A new focused compensation-audit test file under dotnet/tests/Pencil2.Infrastructure.Tests/Audit if it avoids touching unrelated fixtures

## Work

Do not drop a valid TeacherId group due to its first name being blank. Prefer a non-empty name in the same ID group. For a genuinely ID-only group resolve the teacher by ID using the existing ITeacherRepository (TeacherService.cs defines Find/List), and verify data school year before accepting that identity/name. Do not use fuzzy matching or a different-year teacher. Add the dependency through the existing DI mechanism without breaking existing callers; coordinate only necessary DailyReportService wiring in AppComposition. If resolution is unavailable, retain the row with an honest Arabic missing-name label and use the ID for timetable lookup and dedupe. Do not leak storage keys or invent a person's name.

Do not mutate old attendance data as a side effect of a read. Preserve existing aggregation, no-write administrative context and compensation logic.

Make CompensationSession participate in the existing ICycleScoped audit metadata contract so known cycles reach audit_log. Do not change compensation query/capability/year scope or assume unknown legacy cycle values.

## Acceptance and verification to prepare

Meaningful cases: ID-only absence with resolvable same-year teacher retains row/lessons/lost hours; first group name blank but later name present does not disappear; unknown or mismatched-year teacher is not substituted and the absence remains; existing named cases unchanged. Variants should share setup via theory when appropriate.

Verify actual audit persistence for a CompensationSession with a known cycle and an unknown/null cycle using the existing real temporary database fixtures, not a mock audit callback. Parent runs the relevant Staff and audit/repository tests.

## Comments

### Completion — 2026-11-08

Implemented C03 and C06. Parent separated missing-name display text from identity lookup and verified repository injection, same-year live-teacher resolution, and real persisted cycle audit data.

Final full-solution validation: 4,652 passed, zero failed, zero skipped. See [implementation report](../implementation-report.md), [parent review](../parent-review.md) and [test evidence](../validation/test-evidence.md). The Status field remains the repository's triage label; Execution records completion.
