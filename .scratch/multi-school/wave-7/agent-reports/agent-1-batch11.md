# Wave 7 — Track 1/6: Batch 11 completion (backup/restore/load gaps)

Synthetic data only (`DEMO-A`/`DEMO-B`), local isolated loopback lab only. No D01–D08
decision granted or claimed, no D03 judgment, no reviewer signature, batch 13 not
opened, features 14/15 untouched. Fixes below are test-only; no production behaviour
changed. `Pencil2.App/appsettings.json` not touched (`ServerPilot.Enabled = true`
preserved; verified clean in `git status`).

## Files changed (owned files only)

| File | Change |
|---|---|
| `dotnet/tests/Pencil2.Server.Tests/MultiSchool/Batch11LocalCompletionTests.cs` | Added test (d) representative-volume age round-trip + two private helpers (`InsertRepresentativeVolumePrerequisitesAsync`, `InsertRepresentativeVolumeAsync`, `VolumeCountsAsync`). Existing tests (a)/(b)/(c) and the age/PG tool resolution untouched. |
| `dotnet/tests/Pencil2.Server.Tests/MultiSchool/Batch11HttpAfterWalRestoreTests.cs` | **New file.** HTTP-after-point-in-time-restore test on `SyntheticSchoolHost`. |
| `dotnet/tests/Pencil2.Server.Tests/MultiSchool/Batch11O06ConnectionBudgetTests.cs` | Added 3 pure `[Fact]` determinism tests for the measurement math. No live O06 test changed. |
| `dotnet/tests/Pencil2.Server.Tests/MultiSchool/Batch11O06LoadHarness.cs` | Documentation only: exact coordinator solo command added to the class summary. **No threshold changed.** |
| `Batch11O04EncryptedBackupTests.cs`, `Batch11O05PointInTimeRecoveryTests.cs` | Read, not edited. |

No shared file was edited (no `Program.cs`, `RegistrySchema.cs`, `TenantRouter.cs`,
`LoginViewModel.cs`, csproj, or appsettings change). The new test file is picked up by
the SDK-style test project glob — proven by discovery in the runs below; no csproj
integration step is needed.

## Design decisions

### (a) Age round-trip + representative volume

- Kept the existing environment contract exactly: `PENCIL2_TEST_AGE_BIN` (dir with
  `age.exe`/`age-keygen.exe`), `PENCIL2_TEST_AGE_RECIPIENT` + `PENCIL2_TEST_AGE_KEY_FILE`
  (both, or a throwaway keypair generated in the run dir), `PENCIL2_TEST_PG_BIN`
  (or `PENCIL2_TEST_PGDUMP_PATH`/`PENCIL2_TEST_PGRESTORE_PATH`). Verified in code
  (`PrepareAgeEnvironment`, `RequirePgTools`) and by execution: with tools supplied the
  round-trip runs; without `age` under required mode it fails explicitly in 18 ms with
  guidance (see Runs). Never a silent pass, secret values never printed (password only
  via child `PGPASSWORD`).
- New volume test `RepresentativeSchoolVolumeAgeRoundTripTimingRecordedWithoutAcceptance`
  seeds the **real school tables** of fixture school B with `generate_series` inserts:
  sections (القسم) 60, student records 2,000, teachers 200, grade records (سجل النقطة)
  10,000 (2,000 × 5 subjects), absence days (يوم غياب) 8,000 (2,000 × 4 dates) =
  **20,260 synthetic rows**, marked by `B11VOL-`/`B11V`/`B11T-` prefixes so source and
  restored counts are exact predicates. Surrogate ids are left to identity defaults.
  The whole school database is then dumped (`-Fc`), age-encrypted, decrypted
  (plaintext/decrypted SHA-256 must match, sidecar verified), and restored into a
  separate empty database; per-table counts and `school_identity.tenant_id` must match.
  Durations are recorded numbers only — compared against nothing (D03 pending).
- Two deterministic setup bugs in my new seed were caught by the lab and fixed before
  the passing runs (not load/threshold iterations): (1) `grades.subject` FK to
  `education_subjects` required seeding the five subjects; (2)
  `education_subjects.sort_order` is NOT NULL in the PostgreSQL schema. Both fixes are
  in the prerequisites insert.
- Honest limitation: rows are synthetic-generated (minimal fields, no audit-interceptor
  side effects — raw SQL mirrors the existing HostTests seed pattern), and the test
  writes a plaintext dump into its temp run dir (pre-existing LocalCompletion pattern).
  Production `backup.sh` still streams `pg_dump -Fc | age` with no plaintext on disk;
  that contract is pinned by the untouched O04 static tests.

### (b) HTTP after restore — strongest available equivalent, physical gap stated

The physical drill `deploy/postgresql/scripts/pitr-restore.ps1` restores probe-only
databases (`pitr_probe`: registry/school-A/school-B names with a single probe table, no
school schema, no `school_identity`, no EF migration history), so no HTTP school route
can serve its output — the tenant router would (correctly) refuse the destination.
Building a second WAL cluster inside xUnit would duplicate that script and fight its
port/process lifecycle.

Therefore the new test proves the HTTP layer with a **logical point-in-time equivalent**
over the real production seams, and says so in its output (`restoreKind=logical-pg_dump-pg_restore`,
`physicalWalReplay=false`):

1. `SyntheticSchoolHost` (Testing env) + mutable credential resolver; login A and B over
   HTTP (pilot client); write pre-target absence-day markers in both schools.
2. Recovery target = custom-format `pg_dump` of school B.
3. Post-target writes in B and A over HTTP.
4. `pg_restore` into a separate empty DB; fixture-equivalent grants for the limited
   runtime role (public-table DML, SELECT-only identity/migration history).
5. Operator repoint: registry `database_name` → restored DB. The registry trigger
   raises `AccessGeneration`; the router fences the old route and revokes the restored
   snapshot's sessions on next resolve.
6. Assertions over HTTP: old B session → 401; fresh B login reads student roster,
   pre-target marker **present**, post-target marker **absent**, writes a new absence
   day and reads it back; school A session/generation unchanged, its post-target row
   present, keeps writing. DB-level cross-check: restored B holds exactly 2 absence
   days for student 100 (pre-target + post-restore), original B holds 2 (pre + post).

Interpretation note: the brief said “pre-target marker absent”. That contradicts PITR
semantics (commits at/before the target survive; wave-5 review: “ظهرت علامة ما قبل
الهدف وغابت التالية”). I implemented and asserted the correct semantics
(pre-target present, post-target absent) and flag the wording here for the coordinator.

### (c) O06 — determinism pinned, thresholds unchanged, load NOT run here

- Added pure facts: nearest-rank percentile values, permutation invariance of
  percentile/success-rate, empty-sample `NaN`, and spec starting budgets 5/8 with the
  reserve split summing to `ReserveTotal`. No latency number is pinned or changed.
- **Threshold discrepancy flagged, nothing changed:** the brief cites budget-5 p95
  3000 ms, but the code currently carries `P95Budget5Ms = 4000` (coordinator-adjusted
  2026-12-14, comment at `Batch11O06LoadHarness.cs:53-63`), `P95Budget8Ms = 5000`,
  budgets 5/8. Per “thresholds unchanged” I altered none of them.
- **O06 load was not run by this track — left to the coordinator solo run.** Reason:
  six tracks share this host concurrently right now, and wave-5 measured exactly this
  hazard (42/44 under parallel load vs 44/44 solo). Running 10–16 workers here would
  measure my neighbours, not O06. Exact solo command is documented in the harness
  class comment and repeated under Integration notes. If the coordinator's solo run is
  red, it is recorded as measured — not rerun chasing green, not fixed by raising bounds.

## Exact commands run and real results

Lab (all runs serial, `-p:XunitMaxParallelThreads=1`): disposable PostgreSQL 19.0
cluster initialized from the coordinator binaries
(`%TEMP%\pencil2-phase6-pg19-30252879f72d4f5fa252ed9a36f34a5d\pgsql\bin`, untouched),
loopback `127.0.0.1:55471`, trust auth, synthetic superuser `wave7admin` (no password
existed). age 1.4.0 downloaded from the official GitHub release zip and verified:
SHA-256 `127128B0B996B289F83515CF623665C720260CBFBB3546FBF5954E5F50B7B45F` matched the
WinGet installer manifest before use; extracted only inside the disposable lab.
Environment per test process:
`PENCIL2_TEST_POSTGRES19_CS=Host=127.0.0.1;Port=55471;Username=wave7admin;Database=postgres`,
`PENCIL2_TEST_PG_BIN=<pg19 bin>`, `PENCIL2_TEST_AGE_BIN=<lab age dir>`,
`PENCIL2_REQUIRE_POSTGRES_TESTS=1` (throwaway age keypair generated per test; no
recipient/key env set). The lab cluster and age copy were stopped/deleted after the
runs; the coordinator PG19 install was not modified.

| # | Command (filter) | Result |
|---|---|---|
| 1 | `dotnet build dotnet/tests/Pencil2.Server.Tests/Pencil2.Server.Tests.csproj` | Succeeded, 0 warnings, 0 errors (final build after last edit; earlier builds caught/fixed 2 missing-using errors in the new file) |
| 2 | Volume test, iteration 1 (`RepresentativeSchoolVolume…`) | **Failed 18 s** — my bug: `23503 FK_grades_education_subjects_subject` (subjects not seeded). Fixed. |
| 3 | Volume test, iteration 2 | **Failed 13 s** — my bug: `23502 education_subjects.sort_order NOT NULL`. Fixed. |
| 4 | Volume test, iteration 3 | **Passed 1/1** |
| 5 | Volume test, detailed capture run | **Passed 1/1**, output: `sections=60 students=2000 teachers=200 grades=10000 absenceDays=8000 totalRows=20260 restoredTotalRows=20260 countsMatch=true checksumMatch=true volumeInsertMs=1583 dumpMs=712 encryptMs=50 decryptMs=48 restoreMs=3278 totalRoundTripMs=4088 archiveSizeBytes=400606 plaintextSha256=07d26070ecb45be5e94771adc1dcf3299b4e3a18964896f014d0b7e44dcd6453 archiveSha256=0bbb4e114c84f8072109d2adc438b50d6a185c5357c8f0dc1e86f9717b2d68f4 simulationOnly=true acceptedForOperations=false d03Judgment=none-pending` |
| 6 | HTTP test (`HttpLoginReadWriteAfterPointInTimeRestore…`) | **Passed 1/1 in 68 s**, output: `generationB 1->2 generationA 1->1 dumpMs=609 restoreMs=3138 preTargetMarkerPresent=true postTargetMarkerAbsent=true oldSessionRejected401=true freshLoginReadWrite=true schoolAUnaffected=true restoreKind=logical-pg_dump-pg_restore physicalWalReplay=false simulationOnly=true acceptedForOperations=false d03Judgment=none-pending` |
| 7 | Existing LocalCompletion (a)/(b)/(c) by name filter | **Passed 3/3 in 1 m 16 s** (no regression; their internal output lines not captured in this combined run — not invented here) |
| 8 | New determinism facts (no PG env) | **Passed 3/3, 45 ms** |
| 9 | Explicit-fail probe: volume test, PG present, `PENCIL2_TEST_AGE_BIN` removed, required mode | **Failed as designed in 18 ms**: `age round-trip environment is required for this test: age was not found. Set PENCIL2_TEST_AGE_BIN …` — proves no silent pass |

Not run, by design: O06 load phases (see above); full `Pencil2.Server.Tests` suite
(would run other tracks' live tests concurrently on the shared host); O04/O05 suites
(files untouched; previously green in wave-6 follow-up). No number above is estimated.

## Honest skips / gaps

- **Physical WAL replay → HTTP: still missing.** Proven: physical PITR at DB level
  (script/O05, probe DBs) and HTTP after logical restore (this track). Missing seam:
  `pitr-restore.ps1 -Mode InitSource` seeds only `pitr_probe`; nothing seeds full
  migrated school databases into the WAL cluster, and the restored cluster's registry
  is a separate database the host composition cannot point at without operator steps.
- **External Morocco storage: cannot prove locally.** `backup.sh` Morocco-only streaming
  and retention are static-contract tested (O04); no off-host copy was attempted.
  Retention rotation against real targets remains an operational drill.
- **O06 concurrent-load rerun: pending coordinator solo run** (exact command below).
- Representative volume is count-representative on the real tables, not a
  production-shaped distribution (no `student_files`, movements, audit rows; minimal
  teacher/student fields).
- HTTP test host is `SyntheticSchoolHost` (Testing-only composition), not the
  production `Program.cs` host; routing/auth/session code paths exercised are the
  production ones, the composition root is the test one.

## Integration notes for the coordinator

1. **Merge is file-only**: 4 modified/new test files listed above; the new file needs no
   csproj edit (glob-discovered, verified). No production code changed, so per AGENTS.md
   **no `Pencil2.Server` rebuild/redeploy to nibras is required for this track** (nothing
   in `Pencil2.Server`/`Application`/`Domain`/`Infrastructure`/`Contracts` was edited).
2. **CI env debt grows by one**: required-mode CI must provide `age` +
   `PENCIL2_TEST_PG_BIN` (PG CS already mandatory) or consciously exclude the three
   age-dependent tests in `Batch11LocalCompletionTests` — (a) `AgeRoundTripRestores…`,
   (c) `RestoreMeasurementLarger…`, (d) new `RepresentativeSchoolVolume…`. The new HTTP
   test additionally needs `pg_dump`/`pg_restore` via `PENCIL2_TEST_PG_BIN` in required
   mode. No workflow file was edited here (not owned).
3. **O06 solo command** (also in `Batch11O06LoadHarness.cs` class doc): set
   `PENCIL2_REQUIRE_POSTGRES_TESTS=1`, loopback `PENCIL2_TEST_POSTGRES19_CS`,
   `PENCIL2_TEST_PG_BIN=<pg19 bin>`, then
   `dotnet test dotnet/tests/Pencil2.Server.Tests/Pencil2.Server.Tests.csproj --filter "FullyQualifiedName~Batch11O06" -p:XunitMaxParallelThreads=1`.
   Run once, alone; record whatever it measures.
4. **Script changes needed (ops/coordinator, not done):**
   - `deploy/postgresql/scripts/pitr-restore.ps1`: add a mode/switch that seeds full
     migrated school schemas (EF migrations + `school_identity` + registry tenant rows
     + a directeur user) into the InitSource cluster, so a promoted restore can be
     served over HTTP after the documented operator repoint. Until then “HTTP after
     physical WAL restore” stays an open operational gap; my logical equivalent is the
     ceiling for xUnit.
   - `encrypted-roundtrip.ps1`: probe-only by design (fixed `synthetic_source`/`probe`);
     no change required for the volume test — whole-database per-target coverage is
     `backup.sh`'s job. Optional generalization only if the coordinator wants the
     probe drill at volume.
   - `backup.sh`/`check-backup.sh`: no change needed for this track.
5. Re-run order suggested for the final lab: determinism facts (no DB) → HTTP test →
   LocalCompletion incl. volume (age+PG) → O04/O05/O07/O08/O10 → O06 **last and solo**.

## ADR / decision conflicts

- **ADR-0003**: the single-school-database assumption amendment (wave-1 decision,
  proposed) is the known basis of all multi-school test work in this tree; this track
  neither ratifies nor overrides it. Tests use the fixture's synthetic registry +
  per-school databases exactly as the proposed amendment describes.
- **ADR-0004** (four school roles): untouched; tests login as `directeur` only.
- **D01–D08**: none granted, claimed, or signed. **D03 specifically**: all durations
  above (volume insert 1583 ms; dump 712/609 ms; encrypt 50 ms; decrypt 48 ms; restore
  3278/3138 ms; round-trip total 4088 ms on 20,260 rows / 400,606-byte archive) are
  recorded lab measurements on synthetic data — explicitly **not** an RPO/RTO judgment,
  and the proposed targets (15 min / 2 h / 30 min / 15 min / 5 s) remain unapproved.
- **Threshold wording conflict** (brief 3000 ms vs code 4000 ms budget-5 bound) and
  **pre-target marker wording** are flagged in (b)/(c) above; neither was silently
  “fixed” by changing code semantics — thresholds were left byte-identical, PITR
  semantics were implemented correctly and disclosed.
