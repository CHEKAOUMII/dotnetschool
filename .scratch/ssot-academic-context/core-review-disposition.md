# Parent triage of core review — 2026-11-03

> Historical triage during implementation. The final fixes include immediate
> session invalidation, revision-checked preview registration, failed-claim
> cleanup, and disposal cleanup. See [implementation report](implementation-report.md).

The parent read `parallel-review-core.md` and compared its inspected hashes with
the current source. Implementation is still active; this is not final acceptance.

## CORE-01 — Pending-stage invalidation

Accepted as an implementation requirement, with part of the review now stale:
`ImportStageStore.InvalidatePending` and
`ImportPipeline.InvalidatePendingStages` have since been added. The store removes
only pending stages and preserves committing/committed stages.

The parent inspected the current call chain. The view-model calls invalidation
from `RefreshStateAsync` only when its previous context was nonempty and changed.
An ordinary shell destination change recreates the page: the old page is disposed
and the new page starts with an empty context. Its first refresh therefore does
not take that context-changed branch. The disposed page still does not discard
its tokens in the inspected version. No central session/user-switch invalidation
hook was found in the inspected source paths.

Therefore the remaining requirement is end-to-end invalidation on actual
year/cycle/user changes, including away-and-back token replay, with a focused
behavior test. Merely adding the store method or validating cycle equality does
not establish that property.

A new direct comparison with the live session year is not automatically the only
acceptable solution. The implementation must preserve the explicit contract that
a commit already claimed/in progress is not aborted or retargeted by a later
context switch. Review the atomic claim/invalidation ordering before adding an
extra live-context rejection after claim.

## CORE-02 — Page disposal

Confirmed in the inspected `ImportCenterViewModel.Batch.cs`: `Dispose` cancels
the batch CTS and calls base disposal without discarding pending previews. Fixing
only disposal is narrower than the full session-switch rule, so verify both.
Ensure cancellation/disposal cannot allow an awaited preview to register a new
orphaned stage after cleanup.

## CORE-03 — Provisioning comment

Confirmed: the XML comment still names persisted `school_identity` as the sync
authority while the code now uses the date-derived current year. Align the
comment during final documentation cleanup.

## Verification remaining

Recheck these conclusions against the implementer's final files and tests. This
triage executed no build/tests while the implementer owns those gates. No source
files were changed by the parent in this triage.
