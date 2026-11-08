# Finding traceability

Raw reports are unverified provider output and are preserved intact. This table records every raw finding and the parent's disposition. A missing reproduction is not proof that a broad subsystem is safe.

| Raw ID | Disposition | Evidence / reason |
| --- | --- | --- |
| R1-F1 | C01, retained with corrected paths and impact | All-year backfill SaveChanges meets production year backstop; startup logs and continues. |
| R1-F2 | Unconfirmed hardening gap; same as R2-F1/R4-F2 | FET plan list is omitted from snapshots, but unfinished plans remove themselves and failures normally unwind/dispose the outer unit. No recover-and-reuse caller demonstrated. |
| R1-F3 | Not substantiated | Report cites nonexistent infrastructure gate paths and a Shell restore call not present in the current source. No actual restore/read corruption path established. |
| R1-F4 | Rejected | Only one AddCorrectionStores invocation exists, in AppHostFactory. |
| R1-F5 | Not substantiated | Actual caller is FetTimetableCommitter, not the claimed file watcher. No shutdown-race reproduction or retained lifetime established. |
| R2-F1 | Duplicate unconfirmed gap | Same snapshot omission as R1-F2/R4-F2. |
| R2-F2 | Not substantiated as submitted | Cited year inputs are read-only/session-initialized, editors track context, and Prepare rejects mismatches before the reason dialog. No normal UI trigger demonstrated. |
| R2-F3 | Contested policy assumption | SetDone has the documented ID-only/backstop exception (D-SA2); compensation read scope lacks a cycle parameter, and Q9 retains legacy cross-cycle performance inputs. A stricter write-scope contract was not established. |
| R2-F4 | No demonstrated vulnerability | Exact target/effect checks exist downstream; self-matching also checks confirmation validity. Code shape alone does not demonstrate an unauthorized write. |
| R2-F5 | Unconfirmed earlier-validation concern | Capability checks and production year backstop exist; no bypass or concrete current failure established. |
| R3-F1 | Rejected as stated; narrower stale-intent question open | Actual code reads fresh JSON inside the unit and passes both revision and generation. Unrelated structural edits before that read are preserved. |
| R3-F2 | C02, retained with cancellation-contract caveat | Active commit gets outer ct instead of the linked batch token. |
| R3-F3 | Known partial-delivery limitation | Delivery status/spec explicitly leave Started unresolved without executor-exclusion proof. ADR-0002 is proposed. Unconditional interruption sweep would be unsafe. |
| R3-F4 | Excluded low-value nit | Unused constants do not establish broken intentionally unresolved section mapping. |
| R4-F1 | Rejected | Both real mapping correction entry points already enter IUnitOfWork; leases borrow the same context with ownsContext=false. Claimed independent commits do not follow those paths. |
| R4-F2 | Duplicate unconfirmed gap | Same as R1-F2/R2-F1; no current recover-and-reuse caller shown. |
| R4-F3 | Not substantiated | LookupSeeder uses IgnoreQueryFilters; student section ensure revives rows. A broken actual delete/recreate entry path was not demonstrated. |
| R4-F4 | C05, downgraded | Composite restore returns false; current audit-screen trigger not found. |
| R4-F5 | C06, narrowed | Known cycle becomes null audit metadata; current cycle-filtered audit-reader impact was invented. |
| R5-F1 | Rejected as null-input crash; context for C03 | Request TeacherName is non-nullable. Valid empty-name records support C03, not the asserted normal UI null exception. |
| R5-F2 | Documented exception | D-SA2 explicitly permits ID-only compensation toggling to rely on the production year backstop. |
| R5-F3 | C03, retained | ID-only grouping is followed by name-empty skip. |
| R5-F4 | Rejected | DeleteAsync already validates the group and requires StaffWrite. |
| R5-F5 | Rejected | Session year/actor cycle precedence is explicitly documented and intentional. |
| R6-F1 | C04, retained and reproduced | Workspace allows H2–H3 to H1–H2; teacher-tab preview rejects it. |
| R6-F2 | Not promoted; identity parity test recommended | Screen/print predicates differ, but a supported serialized document and selectable key producing the claimed omission was not demonstrated. GetTeacherLessons does not match by TeacherId as claimed. |
| R6-F3 | Rejected as stated | Explicit WPF ContentPresenter template rendered for null and non-null content in an isolated probe, contradicting the stated framework rule. |
| R6-F4 | C07, downgraded | Direct MessageBox lacks RTL options; no dispatcher failure established. |
| R6-F5 | Not substantiated | Session has one workspace, not the claimed old-workspace cache. An event cycle without an external root is collectible. |

## Synthesis rules

C01–C04 are concrete source-backed behavior findings; C04 also has a runtime reproduction. C02's token behavior is proved, while the intended finish-current-file cancellation contract should be explicit. C05–C07 are limited API/metadata/presentation items. None establishes the raw reports' alleged security bypass, database corruption, or permanent memory leak.

The three snapshot warnings are one possible hardening task, not three independent defects. Do not count agreement among reviewers as verification. The parent read actual callers, guards, implementation files, tests, and accepted decisions before retaining findings.

