# Confirmed historical teacher corrections
Status: ready-for-agent
Delivery: teacher editor route implemented, production-registered by parent and verified with 34 passing App regression tests; other teacher operations remain05
Owner: Copilot gpt-6.1-terra, reasoning_effort high
Related: 01, 05, 07

Deliver the real teacher editor correction path using CorrectionExecution: capture immutable changed inputs and expected row state before the warning/reason/confirmation, require YearReopen plus TeachersWrite, bind the exact annual teacher ID/year/cycle and mutation digest, refuse stale or foreign records, and return to read-only after completion/cancellation. Mapping a source name must never rename a teacher implicitly. Preserve normal current-year edits and original annual teacher metadata/affiliations unless explicitly part of the reviewed operation.

Own teacher service/editor/view and teacher correction descriptors/tests, plus narrow AcademicWriteGuard/ClosedYearBackstop adapter additions. Do not edit the separate immutable-rule save guard/Pencil2DbContext owned by08, FET/timetable owned by02, or rule packages owned by10. Extend existing adapters additively, preserving the student route and indirect rule checks. Prefer a teacher-specific composition extension and give the parent the exact additive registration call if shared composition is in use.

Completion requires reachable warning/reason UI and real service/EF/audit behavior tests: successful historical teacher correction, ordinary historical refusal, cancelled/stale/reused/wrong-actor/year/cycle/input-digest refusal, current-year parity, original annual data unchanged elsewhere, transactional audit/rollback. Inventory affiliation/assignment historical corrections still needed by05 honestly; do not silently unlock all teacher effects or claim them complete from an editor-only route.

## Comments

Parent added AddTeacherCorrections in AppHostFactory after AddPencil2Application and verified the final normal Release App UI regression selection (34 passed, no source override). See validation/progress.md; the whole academic-policy feature is not complete.

- Implemented the bounded `teacher.update` editor correction, tracked EF persistence, narrow guard/backstop adapters and focused tests. Historical affiliation, assignment, delete, import and mapping corrections remain separate work for 05.
- Parent must add `services.AddTeacherCorrections();` after `services.AddPencil2Application()` in `AppHostFactory.ConfigureServices`; until then the production action is intentionally unavailable. See `validation/09-teacher-corrections.md` for the API, real test results, concurrent FET build interruption and remaining limitations.
