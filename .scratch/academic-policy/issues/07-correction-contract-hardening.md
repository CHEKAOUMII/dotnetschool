# Complete the reusable operation correction contract and rollover compatibility
Status: ready-for-agent
Delivery: partial — student contract, UI and persistence foundation implemented; rollover and non-student integration remain blocked/incomplete. See validation/07-correction-contract-hardening.md.
Owner: Copilot gpt-6.1-terra, reasoning_effort high
Related: 01, 05

The first ticket 01 implementation is partial; see validation/01-historical-corrections.md. Complete a reusable actor/session/cycle/year/operation-bound correction execution contract, enforcing it in AcademicWriteGuard and EF save/audit. Invalidate confirmation on completion/failure/cancellation/context or session change, prevent reuse and wrong targets, and avoid a global unlock. Integrate and test the existing student correction UI against it. Keep the actual module capability and YearReopen checks.

Preserve explicitly authorized normal stage transition/rollover using the narrow transition's actual source/destination effects and audit, not a blanket exemption. Fix owned service authorization regressions and deterministic-clock tests. Do not weaken cross-cycle affiliation permissions or silently broaden them; inspect and test legitimate roles/scopes.

Completion requires focused tests for one-shot/scope/session cleanup, current-year normal writes, historical read/refusal/correction, audited transaction rollback, indirect rule ownership, and legitimate rollover. Other module correction UI and import/mapping/timetable callback wiring are still required in ticket 05; provide the exact stable integration API and entry-point inventory for that work. Do not label ticket 01 complete until its remaining coverage is delivered.

## Comments
