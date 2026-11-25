# Continue the interrupted teacher implementation

The user says quota has reset and explicitly requests continuation. Resume the same implementation. Keep deepseek/deepseek-v4.1-flash latest at max effort. Do not delegate or change models.

The previous CLI process no longer runs and did not write a completion/handoff. Its last recorded tool was a focused dotnet test for TeacherDocumentPdfTests. Existing source edits remain. Continue from them; do not reset, delete, recreate or roll back unrelated work. Read the original .scratch/teacher-personal-form/implementation-brief.md and spec.md as needed. Finish the working feature, focused tests, PDF rendering and execution/handoff.md.

One confirmed requirement mismatch must be corrected before completion: TeacherWorkspaceViewModel currently permits output after selecting UseTimetable/UseAssignments, without fixing inconsistent records. The user explicitly chose to SHOW THE DIFFERENCES AND REQUIRE THEIR ACTUAL SETTLEMENT BEFORE PRINTING. Choosing a preferred data source is not settlement. Block final output while actual differences remain. Remove the misleading source-choice bypass, preserve concrete differences and provide actionable guidance to correct assignments/timetable, then reload/revalidate. Cover this behavior with a meaningful regression test.

The reviewer built the original source snapshot successfully with zero warnings/errors, using execution/baseline/dotnet and separate execution/baseline-artifacts. That baseline includes dotnet/.editorconfig and global.json; retain the repo's analyzer rules. Do not weaken architecture/analyzer tests or modify unrelated production code to pass feature checks. The original running GUI must not be killed to release build output; use a separate artifacts path when necessary.

Check these concrete integration risks as part of finishing your implementation:

- Child-only qualification/service edits must update the profile aggregate's concurrency/audit stamp, and concurrent creation after an absent-profile load must not silently overwrite another edit.
- New profile persistence must participate in the appropriate audit/year protections; keep nullable answers distinct from zero/false.
- Reject non-finite numeric inputs (NaN/Infinity) for hours and scores, not only negative or out-of-range finite values.
- The concise information card should retain contact data. Translate raw source/scope storage codes in user-facing output.
- Preserve immutable document capture and verify a realistically populated normal personal form is exactly two A4 pages with assigned classes/timetable content.
- Clean up accidental joined declarations/initializers from chunked writes, using the repository style.

These are implementation correctness checks, not a request to spawn another review agent. Complete the work yourself, validate, and write the requested handoff with actual outcomes and any real remaining failures. Do not commit, push, open PRs, or touch the live database.
