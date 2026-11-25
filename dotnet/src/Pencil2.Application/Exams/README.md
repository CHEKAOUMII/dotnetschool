# Exams

## Overview

Exam session planning, room allocation, proctor invitation tracking, and deterministic fair-load proctor assignment algorithms (`Pencil2.Application.Exams`).

## Interface

- `[ExamModels.cs:ExamSessionKind]` — `public enum ExamSessionKind` (`Written`, `Oral`, `Practical`).
- `[ExamModels.cs:ExamSession]` — `public sealed record ExamSession(int Id, string CycleCode, string Label, DateOnly Date, TimeOnly StartsAt, TimeOnly EndsAt, ExamSessionKind Kind, string? Subject, string? Level)`.
- `[ExamModels.cs:ExamRoom]` — `public sealed record ExamRoom(int Id, string Name, int Capacity, int Rows, int Columns, bool IsAvailable)`.
- `[ExamModels.cs:RoomAssignment]` — `public sealed record RoomAssignment(int SessionId, int RoomId, IReadOnlyList<string> StudentCodes)`.
- `[ExamModels.cs:ProctorInvitation]` — `public sealed record ProctorInvitation(int SessionId, int TeacherId, string TeacherName, int? RoomId, DateTimeOffset SentAt, bool Accepted)`.
- `[ExamModels.cs:ProctorLoad]` — `public sealed record ProctorLoad(string TeacherKey, int TeacherId, string TeacherName, int AssignedCount)`.
- `[ExamModels.cs:IExamScheduleService]` — `public interface IExamScheduleService` (`GetSessionsAsync`, `CreateSessionAsync`, `AssignRoomsAsync`, `GetInvitationsAsync`).
- `[ProctorAssignmentService.cs:ProctorAlgorithmVersion]` — `public enum ProctorAlgorithmVersion` (`V1`, `V2`, `V3`).
- `[ProctorAssignmentService.cs:ProctorCandidate]` — `public sealed record ProctorCandidate(int TeacherId, string TeacherKey, string TeacherName, bool IsAvailable)`.
- `[ProctorAssignmentService.cs:ProctorNeed]` — `public sealed record ProctorNeed(int SessionId, int RoomId, int RequiredCount)`.
- `[ProctorAssignmentService.cs:ProctorAssignment]` — `public sealed record ProctorAssignment(int SessionId, int RoomId, int TeacherId, string TeacherKey)`.
- `[ProctorAssignmentService.cs:ProctorPlan]` — `public sealed record ProctorPlan(ProctorAlgorithmVersion Version, IReadOnlyList<ProctorAssignment> Rows, IReadOnlyList<ProctorNeed> Unfilled)`.
- `[ProctorAssignmentService.cs:ProctorAssignmentService]` — `public static class ProctorAssignmentService` providing deterministic proctor assignment (`CurrentVersion = ProctorAlgorithmVersion.V3`, `Assign`, `SummarizeLoad`).

## Invariants

- `[ProctorAssignmentService.cs:ProctorAssignmentService.Assign]` — Selects only available candidates (`c.IsAvailable`), processes needs deterministically in ascending `(SessionId, RoomId)` order, forbids assigning the same teacher more than once in the same session (`(SessionId, TeacherId)` uniqueness), balances proctoring load in `V2`/`V3` by prioritizing teachers with fewest prior assignments, uses ordinal `TeacherKey` ordering for deterministic tie-breaking, and records unmet demand in `ProctorPlan.Unfilled`.

## Side Effects

- `[ExamModels.cs:IExamScheduleService]` — Implementations create and update persistent exam sessions and room assignments in storage.
- `[ProctorAssignmentService.cs:ProctorAssignmentService]` — None (pure scheduling computation).

## Verification

- Run: `dotnet test dotnet/tests/Pencil2.Application.Tests/Pencil2.Application.Tests.csproj`
