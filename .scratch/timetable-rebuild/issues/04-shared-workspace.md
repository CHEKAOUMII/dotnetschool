# One timetable workspace, change sets, Undo/Redo and dirty guards

Status: ready-for-agent
Type: task
Blocked by: 01, 02, 03
Spec: [Approved rebuild specification](../spec.md)
Plan: [Delivery plan](../plan.md)

## Outcome

Own one active-year/cycle draft shared by timetable tabs and redistribution.

## Implementation

- Maintain baseline/revision, candidate operations, live projections, validation, selections, grade-sync intents and pending/session-committed change reports.
- Make add/edit/delete/move/Clear/redistribution change sets atomic Undo units; expose functional Redo and invalidate it on new edits.
- Define explicit Save checkpoint and Cancel changes; clearing saved Undo stacks must not reverse grade side effects.
- Retain work across tabs and redistribution navigation; apply Save/Discard/Stay for workspace exits, closing, sign-out, destination changes and import replacement.
- Bind commands to stable selected identities and cancel obsolete async loads; no teacher-selection or old-year result can mutate the wrong draft.

## Acceptance and validation

- A change through either page updates teacher/student/room projections immediately and survives internal navigation.
- Undo/Redo restores identical document plus pending grade intent state; failed changes do not enter history.
- Save success resets baseline/dirty state only after commit; Save failure preserves exact work and prevents guarded destination change.
- Cancel restores all projections and pending intents; external navigation honors all three dirty-guard choices.

## Comments

- 2026-11-02: Created from the approved grilling decisions. Implementation not started.
- 2026-11-02: Completed implementation of Ticket 04:
  - Atomic Change Sets & Operations: Implemented `TimetableOperationKind`, `TimetableOperation`, `TimetableChangeSet` (supporting `AddLesson`, `EditLesson`, `DeleteLesson`, `MoveLesson`, `ClearLessons`, `RedistributionBatch`), and `TimetableApplyResult`. Candidate state validation prevents invalid edits from entering the draft or undo history.
  - Grade Sync Intent Tracking: Implemented `TimetableGradeSyncIntent` capturing pending grade synchronization intentions (`class, subject, old teacher, new teacher, semesters, records count`) within the workspace undo boundary.
  - Session Change Reporting: Implemented `TimetableWorkspaceChangeReport` with `TimetableChangeState` (`Pending` vs `Committed`), affected period summaries, day, and resource labels for change review and exports.
  - Workspace Engine: Implemented `ITimetableWorkspace` and `TimetableWorkspace`:
    - Owns baseline snapshot, live draft, revision, generation ID, school validation policy, other-cycle occupancy, and automated candidate revalidation via `ITimetableValidator`.
    - Pure candidate validation rejects new or worsened blocking violations without draft or undo stack mutations.
    - Full Undo/Redo stack with redo invalidation on new edits; undo/redo restores both exact document and pending grade intent states.
    - `CancelChanges` restores confirmed baseline, clears undo/redo stacks, pending operations, and grade intents.
    - `SaveAsync` commits through `ITimetableSaveService`; on success, updates baseline and revision, moves pending operations to committed, clears undo stack (preventing reversal of committed grades/database updates), and resets dirty state. On failure, preserves exact draft, pending operations, and dirty state.
    - Live Projections: `GetTeacherLessons`, `GetClassLessons`, and `GetRoomLessons` immediately reflect working draft mutations.
    - Stable resource binding: commands bind explicit resource and activity identities so selecting another teacher does not cross-contaminate operations.
  - Session Coordination & Dirty Guards:
    - Implemented `ITimetableWorkspaceSession` and `TimetableWorkspaceSession` providing a shared singleton workspace instance for the active `(SchoolYear, CycleCode)`.
    - Internal navigation between timetable tabs and redistribution shares the working draft without prompting.
    - Implemented Save / Discard / Stay dirty exit coordinator (`HandleExitAsync`) and WPF dialog integration helper (`TimetableExitDialogHelper.ConfirmExitWithDialogAsync`).
  - DI Registration: Registered `ITimetableValidator`, `ITimetableSaveService`, and `ITimetableWorkspaceSession` in `AppComposition.cs`.
  - Testing & Verification:
    - 15 unit tests in `dotnet/tests/Pencil2.Application.Tests/Timetable/TimetableWorkspaceTests.cs` covering projections, Undo/Redo, candidate rejection, Save success/failure, stable binding, and dirty exit choices.
    - 8 unit tests in `dotnet/tests/Pencil2.App.Tests/Timetable/TimetableExitDialogHelperTests.cs` verifying Save / Discard / Stay dialog mapping and prompt bypass when clean.
    - Solution-wide timetable test suite passed with 225 tests (176 in `Pencil2.Application.Tests`, 13 in `Pencil2.App.Tests`, 36 in `Pencil2.Infrastructure.Tests`).


- 2026-11-03: Review reopened acceptance: substantial implementation exists, but foundation findings remain. See ../review-2026-11-03.md and assignment A in ../assignments-2026-11-03.md. Prior passing-test counts are historical; current source fails Release compilation in FET integration.

## Comments

2026-11-03 R3 investigation: workspace occupancy snapshot and refresh repair remains outstanding; see ../handoff-a5.md. No tests run.


- 2026-11-03 integration follow-through: Workspace snapshots Save requests, rejects concurrent mutation/duplicate saves and releases IsSaving in finally. School-rule changes, lesson changes and reviewed grade intents participate in Undo/Redo/Cancel. See [delivery record](../delivery-2026-11-03.md) for current validation and remaining release checks.
