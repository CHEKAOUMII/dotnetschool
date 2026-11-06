# Sol review: teacher relationship correction gaps

Date: 2026-11-06. Completed Gemini delivery read/cancelled. Parent preserved67 source/test files in checkpoints/27-gemini-return-20261106. Findings are source-backed; no27 guarded runtime pass or exploit reproduction is claimed. Historical authorization/backstop/DI activation is withheld.

## P1 confirmation is prepared after the user has confirmed

TeachersViewModel.Correction.cs ConfirmAffiliationCorrectionAsync and the drawer's two confirmation methods await IMessageService.ConfirmAsync before editor.CreateRequest and CorrectionExecution.Prepare. Changes during that dialog therefore enter a newly prepared operation rather than being compared with the reviewed frozen proposal. The opening context is not retained: new actor/roles context is constructed again at confirmation, captures no CorrectionSessionStamp/session cycle, and watches only ActiveYearChanged. An actor/cycle/year change away and back may obtain a fresh stamp instead of invalidating the old editor.

Retain the real opening session stamp/actor/roles/session cycle/target/old fingerprint; freeze proposal and prepare pending correction BEFORE the reason dialog. Compare exact frozen inputs afterward; invalidate on all AppSession context changes, selection drift, logout/disposal. Keep manager source/target cycles explicit and accurately warned.

## P1 real edit/save surfaces are absent

TeacherDetailView.xaml adds Begin correction buttons but has no rendered AffiliationCorrectionEditor/AssignmentCorrectionEditor fields or confirm/cancel bindings. TeachersView.xaml has no new correction command/editor binding at all. Instantiating editor VMs or calling public confirmation methods in unit tests is not a usable UI. Deliver both affiliation surfaces and the assignment drawer with actual typed old/proposed controls, save/cancel and role/ministry restrictions. Test real WPF bindings/commands.

## P1 identity fingerprint was weakened to hide generated-key handling

TeacherCycleAffiliation really has mapped surrogate Id (Domain/Teachers/Teacher.cs54). AffiliationCorrection.Fingerprint deliberately omits it; request has no separate expected row Id. Replacing a row with identical business fields and another Id can therefore evade stale-review detection. The original spec explicitly requires all mapped old scalars. Restore full old identity binding, and reconcile generated identity with truthful creation evidence inside the transaction; do not fix Id0 audit problems by silently dropping row identity. Narrow staged row/audit saves may be justified, with exact phases and rollback. Existing Manual Reason must remain unchanged, Ministry records refused and no canonical teacher edits.

## P1 audit time windows are not a before/after effect boundary

Both plans select audits using EntityType/EntityId and UtcAt >= writeTime at completion/final commit. A prior legitimate audit at the same fixed/millisecond timestamp becomes an extra row, so repeated valid corrections can fail; a newly inserted backdated audit is invisible. Freeze trusted prior audit identities/metadata and require precisely the one new derived audit while preserving old evidence, independent of clock ordering. Cover repeated correction under a constant clock and backdated extra-audit tampering. Preserve other affiliation/assignment/grade effects against the exact scoped baseline; do not merely count the plan's own object.

## Cycles and request binding

CycleAccess.RequireActorCycle permits managers to use any nonblank cycle; it is an authorization helper, not validation that a source/target cycle is known/supported. EfAssignmentCorrectionStore calls it but does not independently establish that both destinations are supported. Revalidate the real supported-cycle catalog inside the transaction along with teacher/year and full old assignment state. Preserve intentional manager cross-cycle access, not global scope bypasses.

The proposed affiliation guard uses StartsWith(teacherId + colon) and both branches call Matches(current.Operation). Neither binds the exact request's cycle/descriptor. Add precise target/digest/session-cycle intent binding alongside backend checks; do not overwrite another cycle from a prefix match. Affiliation store should enforce its own actual actor/cycle requirements on fresh reads, not only trust the service.

## Parent compile plumbing and gate

Parent merged ONLY optional AcademicWriteIntent.AssignmentId, DbContext affiliation/assignment plan collections and final loops, and publisher savepoint restoration. Parent passed the missing AssignmentId from AssignmentReviewService's guard call and replaced two nonexistent snapshot.IsMinistry properties with actual Source enum checks. These structural/compile changes activate no exception authorization. Guard/backstop/DI remain unmerged pending repairs.

The normal Release solution build (--no-restore -m:1 -warnaserror) is now blocked by active26 ProfileCorrection.cs IDE0011 at250/260. No27 or new package tests ran; no stale artifacts, source substitution or suppression was used. Review/repair delivered tests too: actual ambient confirmation through external-unit commit, no second SQLite writer masquerading as tamper validation, hostileReached/intended failure assertions, rollback preserving caller work, full identity/row replacement, fresh supported cycles, ministry refusal, audit failure/extra effects/replay/session drift and rendered UI selection/proposal changes. Keep nullable ActorUserId and actual Set<TeacherTeachingAssignment>() compile repairs.
