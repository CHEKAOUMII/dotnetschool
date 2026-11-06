# Inventory actual academic write entry points and remaining correction gaps
Status: ready-for-agent
Type: research
Delivery: exhaustive production write inventory and gap analysis completed; reviewable report delivered in validation/19-academic-write-inventory.md; no source changes in this read-only lane
Owner: AGY-CHEKAOUMI-PRO gemini-3.8-flash, thinking_level high
Related: 01, 05, 06

Complete the still-required production write inventory from01. Follow real UI/commands/application services through repositories/raw SQL and actual production composition, not interface names alone. Cover students/profile, teachers/affiliations/assignments, grades, absences/attendance, timetable/import/mappings, rules, shared catalogs/person data and calendar/stage-transition boundaries. Separate true academic writes from permitted lifecycle/document/audit metadata and unavailable ports.

For each concrete production operation record actual route/service/persistence API with source locations, capability/cycle/year source, affected entity/fields, current-year/calendar/EF enforcement, historical default behavior, any reachable exact correction warning/reason/confirmation/audit path and concrete missing acceptance. Trace shared vs annual identity scope from actual schema; do not guess. Classify missing scalar correction route separately from bulk import/clear workflows intentionally still refused. Do not manufacture new ministry rules or treat metadata append/read/export as academic mutation.

Deliver validation/19-academic-write-inventory.md with a complete reviewable matrix, evidence-backed bypasses or missing module correction paths, and prioritized bounded implementation tickets proposed in prose. Specify exact APIs/rows/old-new effects and UI warning integration for each remaining module. No production/test/schema/shared guard edits, no new agents, no live databases or external research. Read other active source as evidence but label in-progress18/17 work rather than claiming it verified.

## Comments

The broad scope must not be declared complete from student/teacher/rule editors and matching alone. Existing stage-transition production persistence is unavailable; inventory that inherited limitation without inventing a replacement subsystem. Current-year general operation behavior must remain compatible, with all meaningful historical correction gaps explicit.

2026-11-05 (AGY-CHEKAOUMI-PRO): Local code investigation completed without modifying any production, test, schema, or guard source files. Produced exhaustive 40-operation production academic write entry point matrix and analysis in `.scratch/academic-policy/validation/19-academic-write-inventory.md`.
Key architectural findings:
1. Delivered and reachable corrections verified: single student editor (ticket 07), single teacher editor (ticket 09), and 6 stage rule edit/reset routes (ticket 11).
2. Active in-progress lanes: FET mapping correction repair (ticket 18) and durable calculation issuance / schema 0023 (ticket 17) documented as in-progress / unverified.
3. Inherited limitation: `IStageTransitionRepository` is an unavailable port (`UnavailablePort.Create<IStageTransitionRepository>()` in `AppComposition.cs#L248`), confirming existing rollover persistence is unavailable without inventing a new subsystem.
4. Intentionally refused workflows: bulk roster import, bulk status updates, bulk grade sheets, bulk monthly absences, and full timetable clear/replacement remain intentionally blocked in historical years to safeguard data preservation.
5. Remaining 01/05 scalar correction gaps: manual grades (`GradesSheetsViewModel`), manual daily absences (`DailyAbsencesViewModel`), historical rule package publication (`EfRulePackageService.PublishAsync`), and `ImportPipeline` fail-closed boundary check.
Prioritized bounded implementation tickets (20-23) proposed in prose for parent orchestrator dispatch. Canonical Status retained as `ready-for-agent`.


Parent review: retained the40-operation map as inventory evidence, with acceptance/count/ticket-number corrections appended to the report. Actual next implementation is21 grades, queued22 absences,23 packages and24 remaining profile/teaching maintenance.20 owns issuance hardening. Parent independently confirmed the ImportPipeline destination bug and fixed it; normal test verification is blocked by18's in-flight compilation. No full01/05 acceptance is claimed from this research return.
