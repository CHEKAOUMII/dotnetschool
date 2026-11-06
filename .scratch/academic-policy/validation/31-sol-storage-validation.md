# 31 — executed latest-movement correction storage gate

2026-11-06. Crouton's four source/test-file repair was read and reviewed; its finished task was cancelled. The independent frozen audit expectations, complete mapped row/timeline checks, synchronous activation and completed-plan final lifetime remain intact. Shared production hooks were already integrated by Sol.

**Latest actual gate: 35 passed, 0 failed, 0 skipped**, normal fresh Release Infrastructure compilation with warnings as errors. Artifact: `test-results/31-infrastructure-final-reviewed.trx`; console detail: `31-infrastructure-final-output.log`.

`dotnet test dotnet/tests/Pencil2.Infrastructure.Tests/Pencil2.Infrastructure.Tests.csproj -c Release --no-restore -m:1 -warnaserror --filter 'FullyQualifiedName~StudentMovementCorrectionIntegrationTests' --logger 'trx;LogFileName=31-infrastructure-final-reviewed.trx' --logger 'console;verbosity=normal' --results-directory .scratch/academic-policy/validation/test-results -v:q`

The guarded migrated cases cover changed/unchanged movement/student rows, exact annual section/status review, retained raw legacy sections, canonical destination requirements, latest/live timeline and date ordering, genuine current/future refusal, stale/forged state, one-shot/non-nesting, audit-trigger failure and real nested retry preserving caller work, protected post-completion row/audit families, and pre-completion persisted audit payload/time/identity mutation synchronized with EF Reload. Intended hostile phases and rollback assertions execute; these are not absent-hook/invalid-schema refusals.

The positive case now preserves the actual prior audit identity set and requires exactly one fresh correction. It verifies the paired before evidence against the captured old row hashes and paired after evidence against the actual persisted rows, including their framework timestamps. This replaced an incorrect hardcoded total count2 (actual automatic creation + explicit prior + correction =3).

First full run:31 passed,4 failed,0 skipped. Parent repaired only fixture/query issues: an Internal movement missing its destination prevented reaching the date-order assertion; raw JSON braces were interpreted as SQL format placeholders, so payload is now parameterized; three post-rollback queries used an unsupported string.Contains comparison overload, now exact expected correction-reason equality. Refusal and rollback assertions were preserved. The later full35-case run passed.

This accepts the bounded backend/storage gate. Movement WPF/UI and whole-solution integration remain pending normal App gates. The older explicit session-change-versus-final-commit boundary limitation in07 is separately under review; this storage suite does not claim it proves that interleaving impossible. User policy remains only the latest live movement and expressly reviewed enrollment, with no historical replay or prior issuance changes.
