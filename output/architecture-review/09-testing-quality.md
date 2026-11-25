# 09 — Testing & Quality Gates

## Verdict

Strong engineering discipline around domain logic, persistence and encryption; weak at the release boundary. Four suites total ~3,251 passing tests (last recorded local TRX runs) with real SQLCipher, real migrations, child-process crash probes, RFC crypto vectors and SHA-256-pinned golden fixtures. Determinism guards (single STA thread, provider pinning, scoped pool clears, literal-`Task.Delay` ban) are unusually good. No P0: every named critical path (encryption, import commit, issuance, year guards, rekey/backup) has automated coverage of some kind. The gap is that CI builds/tests only, never packs, signs, or smoke-tests; WebView2/printing and the actual upgrade path are manual-only. Coverage is unmeasured, so test count is being used as a proxy for confidence.

## Test architecture summary (with approximate counts)

| Suite | Tests (last TRX) | Character |
|---|---|---|
| `Pencil2.Domain.Tests` | 82 (96 Fact/Theory attrs) | Pure unit: grading, calendar, absences, identity, normalization |
| `Pencil2.Application.Tests` | 1,646 (1,206 attrs) | ~1,128 golden-parity cases (10 Electron engines) dominate; remainder service/validator unit tests with hand-written fakes |
| `Pencil2.Infrastructure.Tests` | 683 (943 attrs) | Integration: real encrypted SQLCipher files, `MigrateAsync`, import crash probe, backup/rekey suites |
| `Pencil2.App.Tests` | 840 (969 attrs) | WPF ViewModels/UI on one STA dispatcher, real DI `TestHost`, architecture guard tests |

Pyramid is inverted by design: most tests sit at the top (App + parity), with a thin pure-domain base. That is defensible for a migrated legacy engine where exact parity is the spec, but the 82-test Domain suite is small relative to 840 UI tests. Counts from `dotnet/tests/*/TestResults/{App,Application,Domain,Infrastructure}.trx` (all `failed=0`, `warning=0`); parity expansion in `Pencil2.Application.Tests/Golden/riskParityTests.cs:14-37`, engine case totals in `dotnet/fixtures/golden/manifest.json:5-65`.

Critical-path verdict: **encryption** — RFC 7914 vectors plus original-Electron golden hash (`ScryptVectorsTests.cs:11-43,45-97`); crash-safe rekey with fault injection at each stage (`DatabaseKeyRotationTests.cs:124-162`); real SQLCipher `TryValidateKey` after rekey (`DatabaseKeyRotationTests.cs:29-30,47-50`). **Import commit** — real encrypted DB with migrations (`ImportBatchTestDatabase.cs:22-30,49-63`) and genuine `Environment.Exit(17)` child-process probes at four transaction points (`ImportBatchCrashTests.cs:26-109,225-229`). **Issuance** — real EF store on a migrated temp DB, fake printer only (`StudentProfilePrintIssuanceIntegrationTests.cs:29-35,127-165,257-261`). **Year guards** — service-level with fake calendars/repos (`TeacherServiceClosedYearTests.cs:12-77`); numerous `*ClosedYearTests.cs` across suites. **Backup** — App-level encrypted create/validate/restore/tamper and restore-vs-reader gating (`AuditAndBackupTests.cs:65-149`) plus pre-migration backup and unknown-migration refusal (`PreMigrationBackupTests.cs:32-52,112-141`).

## Findings

| ID | Severity | Finding | Evidence | Recommendation |
|---|---|---|---|---|
| TQ-01 | P1 | CI never packs, signs, or smoke-tests; the application binary itself is unsigned, and all release verification is manual. | `.github/workflows/dotnet.yml:15-31` (restore/build/test/TRX only); `dotnet/package-win-x64.ps1:11-17` verifies only the *WebView2 installer's* Microsoft signature; `dotnet/release/README.md:22-32` lists manual UI checks. | Add a gated publish/pack job, upload the published folder plus hash manifest, and assert an Authenticode signature on the app output; codify the smoke checklist as a checklist artifact. |
| TQ-02 | P1 | Core output paths — WebView2 PDF preview and physical printing — have no automated tests; issuance tests stub the printer. | `StudentProfilePrintIssuanceIntegrationTests.cs:29-35,127-165`; `Pencil2.App.Tests/Timetable/TimetablePdfSnapshotTests.cs:9-21` tests snapshots only; `dotnet/release/README.md:22-32`. | Add contract/integration tests around `PdfViewerHost`/`PdfSaveWriter` and a printer adapter at the seam; keep manual checks for the OS spooler. |
| TQ-03 | P1 | Issuance integration deliberately uses plain SQLite, so issuance × encryption is untested despite encryption being a global invariant. | `StudentProfilePrintIssuanceIntegrationTests.cs:29-35` ("deliberately chosen plain-SQLite boundary"), `:39-42`. | Parameterize the store over the encrypted `TestHost`/`Pencil2DbContextFactory` path and at least one test through SQLCipher. |
| TQ-04 | P2 | No coverage collection or gate anywhere; confidence rests on test counts. | `dotnet/Directory.Packages.props:30-37` (no coverlet), no `.runsettings`/coverage config, `.github/workflows/dotnet.yml:24-25`. | Add `coverlet.collector`, publish a report, and gate critical namespaces (Encryption/Backup/ImportCenter/Issuance) with a reviewed threshold. |
| TQ-05 | P2 | 16 test files build schema from the EF model via `EnsureCreated`, so model/migration drift is invisible there; other suites use real migrations. | e.g. `Pencil2.Infrastructure.Tests/Data/FkMatrixTests.cs`, `Lookups/LookupPlumbingTests.cs`, `StageRules/EfStageRuleSetStoreTests.cs` (16 files from `rg EnsureCreated`); contrast `ImportBatchTestDatabase.cs:60-62`, `PreMigrationBackupTests.cs:20-30`. | Replace `EnsureCreated` with `Migrate` where the table is migration-sensitive; add a model-vs-migrated-schema parity test. |
| TQ-06 | P2 | Golden fixtures have no pinned baseline/tag and no documented provenance or licence; provenance embeds a developer absolute path. | `dotnet/fixtures/golden/manifest.json:3-5` (`"baselineTag": "unpinned"`, `D:\Projects\gestionScholaire3`); `dotnet/tools/GoldenGen/README.md:16-18`; `dotnet/fixtures/README.md:8`. | Record the Electron commit/tag and generator revision in the manifest; add a derived-data NOTICE; scrub absolute paths. |
| TQ-07 | P2 | No dependency-update automation or scheduled vulnerability scan; the only guard is implicit NuGet audit during restore. | `dotnet/.github` has one workflow; `Directory.Packages.props:26-28` comment relies on NU1903 + warnings-as-errors; no Dependabot config. | Add weekly Dependabot for NuGet/actions and a `dotnet list package --vulnerable` gate in CI. |
| TQ-08 | P2 | CI has no NuGet cache and publishes no build artifact from a PR, so feedback is slow and there is no smoke-test target. | `.github/workflows/dotnet.yml:16-31` (`setup-dotnet` without `cache`; upload only `*.trx`). | Enable `cache: true` with `cache-dependency-path`, and upload the publish output as an artifact. |
| TQ-09 | P2 | Version is a hard-coded `0.1.0` on every build, so backup manifests cannot be tied to a release. | `dotnet/Directory.Build.props:13-14` (no CI override despite `IncludeSourceRevisionInInformationalVersion`). | Inject version from tag/build id in CI and assert `BackupManifest.AppVersion` in a test. |
| TQ-10 | P2 | The offline WebView2 manifest records an unverified embedded runtime version; installer freshness is a manual re-verification step. | `dotnet/release/webview2-x64.json:7-9` (`payloadRuntimeVersion: null`, `testedInstalledRuntime`); `dotnet/release/README.md:17-20`. | Extract and pin the payload runtime version during verification and fail packaging on mismatch. |
| TQ-11 | P3 | Suite is dominated by ~1,128 generated parity cases; domain logic has only 82 tests, so raw counts misrepresent actual unit coverage. | TRX counters above; `golden/manifest.json:5-65`; `riskParityTests.cs:14-37`. | Report parity cases separately from hand-written tests; add targeted domain property/edge tests. |
| TQ-12 | P3 | Golden manifest test hardcodes 10 engines/1128 cases, so a legitimate fixture expansion fails for the wrong reason. | `GoldenManifestTests.cs:11,27-28,65`. | Derive expected counts from files and assert invariants (non-skipped, hash-pinned, per-engine cases > 0). |
| TQ-13 | P3 | Temp directories and DB sidecars use best-effort cleanup, leaking state on failed runs; no assertion that fixtures are clean. | `TestHost.cs:61-68`; `ImportBatchTestDatabase.cs:51-53`; `StudentProfilePrintIssuanceIntegrationTests.cs:76-95`. | Track created paths in a fixture and assert cleanup in disposal; use a per-test temp root. |
| TQ-14 | P3 | No flake detection, retry, duration reporting, or failure annotation; only a TRX upload `if: always()`. | `.github/workflows/dotnet.yml:26-31`. | Run failures with `--blame`, publish durations, and quarantine retries with logging. |
| TQ-15 | P3 | Root README tells contributors to run bare `dotnet test`, bypassing the stricter `build.ps1` gate. | `README.md:26-27` vs `dotnet/build.ps1:25-32` (`-warnaserror`). | Document `build.ps1` as the canonical verification command. |

## Strengths

- Real SQLCipher in integration tests, with a `[ModuleInitializer]` pinning the provider before xUnit parallelism and scoped pool resets avoiding process-wide `ClearAllPools()` races (`SqliteProviderInit.cs:1-14`, `TestDb.cs:6-29`).
- Genuine process-boundary crash tests for import commit durability, with bounded 30-second waits and explicit kill cleanup (`ImportBatchCrashTests.cs:111-193`).
- Cryptographic correctness anchored to RFC vectors and the original Electron hash, not self-generated expectations (`ScryptVectorsTests.cs:11-43,33-43`); crash-safe rekey tested via injected faults (`DatabaseKeyRotationTests.cs:124-162`).
- Golden fixtures pinned by SHA-256 in a manifest and verified by a test, with documented divergence handling (`GoldenManifestTests.cs:31-66`; `permissions.divergences.json`).
- Deterministic UI testing: one long-lived STA `Application` thread, non-parallel WPF collection, `FakeTimeProvider`/fixed clocks, and a literal-`Task.Delay` ban enforced by a test (`WpfTestApp.cs:6-40`, `WpfTestCollection.cs:10-14`, `TaskDelayAllowlistTests.cs:1-4,17-65`).
- Central package management with transitive pinning, `TreatWarningsAsErrors`, analyzers, deterministic builds, and PR-triggered Windows CI (`.github/workflows/dotnet.yml:3-11`, `Directory.Build.props:7-15`, `Directory.Packages.props:4-6`).
- Meaningful architecture guards (MVVM, XAML design rules with allowlist, module-availability drift, logging) rather than only behavioural tests.
- No mocking framework in the suites: fakes are hand-written and small, with explicit assertions on external-boundary interactions (no `Moq`/`NSubstitute`/`FakeItEasy` references).

## Top recommendations

1. Extend CI to publish, hash, sign-check and smoke-test the packaged app (TQ-01, TQ-02, TQ-08, TQ-09).
2. Add coverage collection with a threshold focused on Encryption/Backup/ImportCenter/Issuance, and replace `EnsureCreated` with migrations in sensitive tests (TQ-04, TQ-05).
3. Run at least one issuance/backup test through encrypted SQLCipher and add a WebView2/print seam contract test (TQ-03, TQ-02).
4. Pin golden-fixture provenance (Electron tag, generator revision, derived-data notice) and add dependency-update/vulnerability automation (TQ-06, TQ-07).
5. Add flake/duration reporting and document `build.ps1` as canonical verification (TQ-14, TQ-15).

## Open questions

- Are the recorded TRX runs representative of the current HEAD, and do the 1,646/683/840/82 counts still hold on CI?
- Is there an intended signing identity/installer (Velopack vs MSIX) and a release tag strategy that would drive `Version`?
- What is the licence/provenance of the derived golden JSON from the sibling Electron checkout, and is `baselineTag: unpinned` deliberate?
- Does any automated upgrade/rollback exercise exist against a real pre-existing encrypted database, or is that entirely manual?
- Are `NavPerf`, `PdfSpike` and `ImportBatchCrashProbe` results reviewed as release gates, or are they ad-hoc diagnostics only?
