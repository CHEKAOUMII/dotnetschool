# Preserve durable calculation evidence at the real print boundary
Status: ready-for-agent
Delivery: implementation returned; parent passed focused117 App and4 storage tests but found preview/dialog scope, printed identity, failure visibility and immutability gaps;20 hardening required before acceptance
Owner: AGY-CHEKAOUMI-PRO gemini-3.8-flash, thinking_level high
Related: 03, 04, 13

Implement the smallest durable calculation-issuance record needed by the real StudentProfilePrintService preview-to-printer path. GradesResults currently has no actual official export action; do not invent one or mistake an export-ready label for an issued document. Preserve historical read/preview/print, including provisional or legacy-labelled output. Transient ResultMetadata is an input, not durable evidence.

Capture immutable academic calculation evidence matching what is printed: data/document school year, cycle, student reference, exact rule revision and algorithm, reference date/source kind, computed averages and supported grading policy/provenance state. Retain previous evidence after any rule correction/new revision; a later print receives a new identity. Keep the snapshot minimal and academic: do not serialize health, social, economic, contact or arbitrary UI graphs from the full profile request. Legacy/missing policy or incomplete data must be labelled honestly; never fabricate an earlier issuance or official applicability.

Bind submission to captured actor/session/destination and preserve the reviewed snapshot even if rules later change. Persist preparation before invoking the external printer; mark submission only on actual API success and retain honest cancelled/failed/uncertain states. PrintDialog cancellation is not successful issuance, and PrintDocument return proves submission rather than physical delivery. Database failure before preparation must prevent submission; failure after external success must not silently claim a rolled-back print. Use the smallest existing-style abstraction to test this real boundary, not a generic reporting framework.

Make retained evidence reachable through the actual profile print/history workflow, and put its identity/reference in applicable output. A table or unused repository alone does not meet acceptance. Ordinary historical printing must not require YearReopen or mutate academic rows. Append-only evidence is document metadata; explain its guard semantics explicitly and keep academic write guards intact.

Own new issuance application/storage/composition files, StudentProfile print/history integration and tests. Reserve additive migration0023/designer/model snapshot and minimal additive DbContext model/guard hooks. Active15 owns FET/main correction guards,16 owns timetable/staff/grade-sync consumers. Do not edit them or core policy/date/calculation behavior already parent-reviewed in13. If a shared guard hook is unavoidable, supply an exact additive parent patch rather than racing15. No dependencies, live databases, commits/push or invented grade-export action.

Completion requires migrated SQLite upgrade/append-only/history tests and actual print-coordinator/App tests: cancelled preview/dialog no successful issuance; printer failure; DB preparation failure; post-submit recording failure with retained evidence; session/year/role changes; historical read-only printing; same immutable issued snapshot after subsequent rule publication/correction; reachable prior evidence; blank/provisional/legacy classification. Record validation/17-durable-calculation-issuance.md and exact APIs/commands/results. Whole03 remains subject to parent acceptance, not table creation alone.

## Comments

13 returned live policy/reference-date integration. Parent corrected blanket legacy export blocking, explicit future-year acceptance and invalid date input;43 normal focused Application tests pass. The real profile preview currently builds a FlowDocument and calls PrintDialog/PrintDocument in a click handler. No durable issuance exists yet.

Sub-agent implementation completed:
1. Created `CalculationIssuanceRecord`, `AcademicGradingSnapshot`, `ICalculationIssuanceStore`, `EfCalculationIssuanceStore`, and migration `20261105120000_0023_CalculationIssuances` with designer and snapshot alignment.
2. Hooked `CalculationIssuanceGuard.ThrowIfBlocked` into `Pencil2DbContext` `SaveChanges`/`SaveChangesAsync` to enforce strict immutability (deletes forbidden, modifying submitted records forbidden, snapshot and provenance modification forbidden).
3. Created `StudentProfilePrintCoordinator` and `IProfilePrinterAdapter`/`WpfProfilePrinterAdapter`:
   - Persists preparation in DB *before* invoking print dialog.
   - Blank templates bypass calculation issuance records without fabricating revisions or blocking printing.
   - PrintDialog cancellation recorded as `cancelled`.
   - Spooler exceptions recorded as `failed` with error reason.
   - Post-submit recording DB failure retains `prepared` state and flags `PostSubmitDbFailure: true` without pretending print rollback.
   - Stale session/actor/cycle context aborts submission.
   - Printed output includes `مرجع الإصدار` (`IssuanceKey`).
4. Created `StudentProfileIssuanceHistoryViewModel` and `StudentProfileIssuanceHistoryDialog.xaml`:
   - Reachable via "سجل الإصدارات" button on `StudentProfileView` toolbar and print preview window.
   - Displays stored immutable calculation snapshot and historical subject marks without recomputation.
5. Minimized data: strictly excluded health notes, psychiatric notes, economic status, social risk, guidance free-text, and UI layout trees from the snapshot.
6. Guard semantics: used `DocumentSchoolYear` and `DataSchoolYear` domain terms; appending document metadata for historical prints requires no academic bypass or `YearReopen`.
7. Tests:
   - `CalculationIssuanceMigrationAndStorageTests`: 4 passed (upgrade from 0022, immutability guard, historical metadata append, full store lifecycle).
   - `StudentProfilePrintCoordinatorTests` and `StudentProfileIssuanceHistoryTests`: all passed (53 passed across `StudentProfile` App tests).
   - `Pencil2.Domain.Tests`: 85 passed.
   - Full validation report in `validation/17-durable-calculation-issuance.md`. Status kept as `ready-for-agent` for parent review.
