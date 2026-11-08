# Implementation readiness — source review adaptation

## Verdict

Needs work before release. The full current test run is not green, and four source-backed behavior issues remain. There is no implementation change to approve in this review.

## Priority work

1. Address C01–C04 from [critic_report.md](critic_report.md): controlled legacy grade canonicalization, explicit active-file batch cancellation behavior, valid teacher-ID-only daily reports, and moving-lesson self-overlap in the teacher grid.
2. Resolve the two repository verification failures: line endings for the byte-hashed fixture and the XAML spacing/style rule violations. Details and final test counters are in [test-evidence.md](test-evidence.md).
3. Treat C05–C07 as smaller follow-ups: composite-key restore contract, compensation audit cycle metadata, and RTL clear confirmation.
4. Investigate the unconfirmed FET rollback snapshot and teacher-print identity-parity scenarios only with a concrete supported trigger; do not implement raw-report remedies as established fixes.

## Verification status

The current Debug solution test run finished with 4,633 passed, 2 failed, and 0 skipped (4,635 total). Domain and Infrastructure passed; Application and App each have one failing test. The timetable self-overlap finding was reproduced with local application objects. Other retained behavior findings are source-backed and need focused regression cases during implementation.

No security bypass or data-corruption blocker claimed by a raw reviewer survived parent verification as submitted. That does not replace a security audit or prove those broader categories absent.

## EGM and scope limits

Six requested Gemini Flash high-thinking tasks completed across the requested providers. R1 and R4 could not access their EGM persona/standard files, so those specific rubric reads remain incomplete. Their code findings were independently checked; a parent synthesis is not a substitute for the missing fresh-reviewer reads.

The target was source code, not a design document or a bounded implementation plan. These reports adapt the five concerns and are not a formal document-stage sign-off. No product changes, issue tickets, commit, or PR were created. Existing uncommitted work was included in the review.

Use [source-evidence.json](source-evidence.json) to identify the inspected finding-source bytes, and [traceability_matrix.md](traceability_matrix.md) to see the disposition of all 29 raw claims.

