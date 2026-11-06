# Confirmed historical rule successor publication
Status: ready-for-agent
Delivery: integrated and parent-verified for all six rule edit/reset routes; outer-commit confirmation lifetime enforced; broader03/04/05 remain incomplete
Owner: Copilot gpt-6.1-terra, reasoning_effort high
Related: 03, 05, 08

Ticket08's current-year immutable successor paths now pass the parent's normal 85-test combined filter. Implement the six existing coefficient/count/weight historical upsert/reset routes through an exact one-shot confirmed operation, preserving immutable prior rows and source/reason/memo. Bind requested inputs and expected source revision before warning/reason/confirmation; reject changed context, changed active revision, mismatched operation/digest and unrelated effects.

Own rule correction descriptors/effect adapter files, narrow RuleRevisionPublisher/EfReferenceDataService integration, the rule-specific guard/backstop branches, production registration, and rule-specific tests. Do not edit package codec, teacher/student UI, FET/timetable, migrations/snapshot, or grading algorithms.

The effect adapter must describe the actual old-header close/new-draft/publication/cloned-rule rows/change-log/assignment rebind effects for the confirmed source and exact reviewed mutation. It cannot authorize arbitrary historical rule writes or all records in a year. Row immutability remains enabled. Historical read/preview creates nothing; cancellation writes nothing. UI must show target year and values being changed; current-year edits remain normal and unchanged.

Completion requires code/service/UI integration and focused behavior tests for success, wrong scope/digest/revision, cancellation/session changes, prior revision preserved and atomic audit/rollback. Ticket 03's wider scope remains separate. No new official-output subsystem belongs in this ticket.

## Comments

Parent reviewed the service/effect plan/production registration, added commit-time retention/revalidation of confirmations and a real outer-transaction rollback regression, then passed85 focused Infrastructure tests (including UnitOfWorkTests) and63 App UI/regression tests. The complete Release solution build passed with warnings as errors. See validation/progress.md and validation/11-historical-rule-backend.md. This accepts the bounded historical rule-editor path, not the entire academic-policy feature.

The parent's `RuleCorrection` contract, `HistoricalRuleEditor`, and view-model routing are connected to the EF service in production. The service rechecks the reviewed source inside the ambient unit of work, and the rule-specific effect plan validates the successor publication and change log. Confirmed change-log audit uses the same transaction. The editor's production-container scenarios and real SQLite persistence are covered in [backend validation](../validation/11-historical-rule-backend.md). The earlier [publication hardening report](../validation/11-historical-rule-corrections.md) records its narrower, earlier test run.
