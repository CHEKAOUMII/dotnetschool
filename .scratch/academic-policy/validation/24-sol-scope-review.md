# Sol review of remaining historical maintenance scope

Date: 2026-11-05. Research24 terminal delivery read and its finished handle cancelled. This report records source-backed triage, not implementation/test delivery. No new test was run for these adapters.

## Accepted bounded work

26: one known StudentProfileData tab for one annual enrollment, with ProfileWrite + YearReopen. The existing single-tab path writes no StudentRiskSnapshot: SaveTabAsync calls only the tab repository; SaveAllTabsAsync separately persists risk. Preserve that boundary, sanitizer, conflict handling and invalid-tab refusal. An absent tab may be deliberately added. Prior issuance stays immutable.

27: one manual affiliation create/update/remove, or one teaching-assignment decision update. Ministry rows are not overwritten/deleted by this exception. Existing CycleAccess grants managers wider cycle access; bind source and target separately from the session cycle, warn accurately and validate the actual destination. Assignment correction changes only decision fields and optional cycle, preserving teacher/subject/section/import provenance. It does not resolve grade identities.

## Corrections to the research drafts

- ProfileTabService is declared in Application/Profile/ProfileService.cs; AppComposition.cs already registers it transient. Infrastructure registration is Data/ServiceCollectionExtensions.cs. Existing profile/teacher VMs are not partial: small declaration changes are required if new partial files are used.
- Profile target uses the numeric enrollment ID and allowlisted tab key; code/year/cycle remain explicit frozen request fields. This avoids ambiguous parsing of arbitrary student-code strings. Fingerprints cover all mapped old state, including Id/CreatedAt/UpdatedBy and exact stored DataJson bytes, not merely a sanitized projection.
- Display human-readable scope and authorized field changes in the editor/confirmation. Technical hashes are backend evidence and need not be shown to users. No profile payload or raw affiliation note is copied into audit/log/issuance.
- Preserve the existing manual affiliation Reason; the draft's optional extension to editing it is removed. Full-state fingerprints use actual mapped properties, not the draft's inaccurate fixed column count.
- StudentProfileData, TeacherCycleAffiliation and TeacherTeachingAssignment are not IAudited; the actual interceptor currently generates no automatic audit for them. A future-proof duplicate-audit skip is unnecessary. Keep current redaction and add only the actual operation hooks.
- Reject unrelated pending writes before mutation without detaching them. Require independently persisted expected values and full confirmation validity at final commit; a nested caller must not turn completion into a permanent exemption. Supply any required narrow hook as a parent patch, preserving the existing shared publisher/DbContext behavior and FET checks.
- A proposed NOT_COVERED_SEPARATE return is unnecessary in an assignment request that has no grade-write proposal. Exact effect refusal suffices. Track grade identity work separately.

Issues26/27 now have ready-for-agent triage plus authoritative rulings. The original research report remains a historical proposal; these rulings supersede conflicting suggestions and do not grant production acceptance.

## Retained scope under24

StudentFilesViewModel/StudentFilesView.xaml provide an actual checklist surface; absence of a viewer demand is not a reason to waive the historical single-cell case. StudentFile has its own StudentFilesWrite capability and audit behavior, separate from Student's scalar correction. The concrete missing checklist correction remains tracked.

StudentMovement records and the Student section/status side effects are separate from student scalar editing. A movement correction is not always a single-row effect and must not invent a historical stage-transition/replay engine. Refine the smallest genuine correction with evidence before implementation.

A GradeRecord teacher-identity correction remains separate from grade.update and teacher_assignment.review, which preserve those teacher columns. It requires its own precise target/teacher validation and provenance-preserving effect set; bulk resolution is not silently authorized.

These three remaining cases remain explicit under24, pending bounded source refinement. Wholesale historical imports/clears/deletes and the inherited unavailable stage-transition/orientation repositories are not expanded. Whole01/05/06 acceptance stays open.
