# First-wave integration checks

These are pending checks, not a successful delivery record.

Latest verified state: reviewed Release solution build passes; Domain 85 and
Application import/architecture 472 tests pass. The ledger/migration/audit subset
has 14 passing real-SQLCipher tests. First integrated broader Infrastructure
import run passed 137; App composition/import subset passed 106. Exact command
and revision timing are in the logs; later history-reader/crash source additions
still require a final settled-source gate.

- Baseline source capture/build/import tests are complete; 631 relevant baseline
  tests passed before production changes. See validation/baseline.
- Lane B delivered actual storage/migration/test source. Parent static review
  added concurrent real-store finalization coverage and stricter Started fields;
  the 14-test real-SQLCipher subset subsequently passed. Wave-2 orchestration
  and process-termination tests remain separate pending gates.
- Lane C's first Crouton run ended without implementation; its six principal
  files matched the baseline. It was replaced by the authorized AGY/Gemini-high
  task. Do not attribute pipeline changes to the incomplete Crouton run.
- Parent corrected the unsupported compact-constructor syntax after Lane A's
  handoff: same constructor parameters/defaults, supported explicit C# constructor,
  and read-only validated properties. Removed duplicate store/constructor checks
  and retained store-only timestamp/transition checks. Reviewed compilation and
  the focused Application/ledger tests subsequently passed.
- Check EF runtime model against migration snapshot, migration up/down against
  0019 with old grade history, UTC millisecond precision, and status concurrency.
- Run actual pipeline + SQLCipher integration for finalization/audit rollback,
  late cancellation, stage release, year/context guards and absence audit count.
- Do not auto-fail/replay Started without verified cross-process exclusivity;
  track missing history/recovery/crash work instead of claiming milestone A.
- Policy 05 remains needs-info; raw retention and later dependent milestones are
  not complete merely because the metadata ledger compiles.
