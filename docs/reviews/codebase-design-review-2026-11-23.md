# Pencil2 codebase design review

- **Report date**: 2026-11-23
- **Revision**: `master` at `04e52747` plus uncommitted working-tree changes
- **Scope**: Read-only review of the current `dotnet/src` and `dotnet/tests` tree, with relevant ADRs, domain guidance, and existing tests. `.scratch`, `legacy`, generated files, and earlier review reports were excluded from production conclusions.
- **Document role**: Design-review triage artifact, not a build-ready implementation plan.
- **Domain vocabulary**: Canonical terms follow [GLOSSARY.md](../../GLOSSARY.md) and [domain guidance](../agents/domain.md).

## Verdict

The architecture is fundamentally sound: dependency direction is enforced, and several modules are genuinely **deep**—substantial behavior behind small, well-tested interfaces. The main weakness is that important guarantees are not enforced consistently at their **seams**. In particular, database lifecycle exclusion and academic grade eligibility currently depend on which caller path is used.

The review uses **depth as leverage**: a deep module gives callers substantial capability per unit of interface they must learn, while concentrating change, bugs, and verification for maintainers. The deletion test is applied to each candidate: if deleting a module would make its complexity reappear across callers, the module earns its keep.

## Deep modules worth preserving

- **`ImportPipeline` and `ImportStageStore`** concentrate preview, opaque staging, atomic claim, expiry, capacity limits, fresh validation, integrity checking, audit, and terminal outcomes. Deleting them would redistribute this complexity across many callers. [ImportPipeline](../../dotnet/src/Pencil2.Application/ImportCenter/ImportPipeline.cs#L255) · [ImportStageStore](../../dotnet/src/Pencil2.Application/ImportCenter/ImportStageStore.cs#L57)
- **`ClassResultsCalculationService`, `StudentAverages`, and `SubjectAveraging`** provide strong calculation leverage and deterministic policy behavior. [ClassResultsCalculationService](../../dotnet/src/Pencil2.Application/Grades/ClassResultsCalculationService.cs#L14) · [StudentAverages](../../dotnet/src/Pencil2.Application/Grades/StudentAverages.cs#L27) · [SubjectAveraging](../../dotnet/src/Pencil2.Application/Grades/SubjectAveraging.cs#L14)
- **`CorrectionExecution`** concentrates historical-school-year eligibility, reopening, capability checks, actor cycle, single-use enforcement, and revalidation behind `Prepare` and `ExecuteAsync`. [CorrectionExecution](../../dotnet/src/Pencil2.Application/Auth/CorrectionExecution.cs#L29)
- **`PageViewModel` and the normal `NavigationService` path** centralize command guarding, cancellation, busy state, dirty confirmation, leave guards, and disposal. [PageViewModel](../../dotnet/src/Pencil2.App/Common/Mvvm/PageViewModel.cs#L83) · [NavigationService](../../dotnet/src/Pencil2.App/Navigation/Navigation.cs#L293)
- **Document output, issuance freezing, and print coordination** hide substantial FlowDocument and PDF complexity behind reusable interfaces. [DocumentOutputService](../../dotnet/src/Pencil2.App/Common/Documents/DocumentOutputService.cs#L8) · [IssuanceFreeze](../../dotnet/src/Pencil2.App/StudentProfile/IssuanceFreeze.cs#L71) · [StudentProfilePrintCoordinator](../../dotnet/src/Pencil2.App/StudentProfile/StudentProfilePrintCoordinator.cs#L63)
- Infrastructure has strong encrypted persistence, transactional auditing, backup rollback, and concurrency/crash coverage. Project references enforce the intended direction: Application references Domain, Infrastructure references Domain and Application, and App composes the outer layers. [Pencil2.Application.csproj](../../dotnet/src/Pencil2.Application/Pencil2.Application.csproj#L6) · [Pencil2.Infrastructure.csproj](../../dotnet/src/Pencil2.Infrastructure/Pencil2.Infrastructure.csproj#L14)

## Prioritized findings

### 1. High — the write seam can bypass both lifecycle exclusion and academic policy

`ApplyDepartedStatusAsync` calls the repository directly after only a UI-level `ImportWrite` check. [ImportCenterViewModel.cs:1700](../../dotnet/src/Pencil2.App/ImportCenter/ImportCenterViewModel.cs#L1700)

The existing Application operation instead requires `StudentsWrite`, validates the batch limit, checks each student's data school year through `AcademicWriteGuard`, and then writes. [StudentCommands.cs:357](../../dotnet/src/Pencil2.Application/Students/StudentCommands.cs#L357)

The repository leases a standalone context when no ambient unit exists and calls `SaveChangesAsync` independently. [EfStudentRepository.cs:654](../../dotnet/src/Pencil2.Infrastructure/Repositories/EfStudentRepository.cs#L654) App composition gates `IUnitOfWork`, but not these standalone repository writes. [AppHostFactory.cs:172](../../dotnet/src/Pencil2.App/Services/AppHostFactory.cs#L172)

**Impact:** this path can use different authorization semantics from other student writes and can overlap an exclusive backup or restore. A write may target the old database file, fail during replacement, or appear successful immediately before a swap.

Existing lifecycle tests cover shared/exclusive waiting and re-entrant shared work, but do not prove that repository commands are excluded during restore. [DatabaseLifecycleTests.cs:32](../../dotnet/tests/Pencil2.App.Tests/Services/DatabaseLifecycleTests.cs#L32)

**Deepening direction:** route this operation through the guarded Application command, then make lifecycle participation unavoidable for every write adapter exposed to App. Keep the gate App-owned per D-RF16 rather than moving App types into Infrastructure. Add tests proving repository commands cannot execute during restore and that restore waits for in-flight writes.

### 2. High, policy-dependent — official grade eligibility is split

Class and council calculations explicitly exclude unified, local, regional, and national exam-marker grades. [ClassResultsCalculationService.cs:475](../../dotnet/src/Pencil2.Application/Grades/ClassResultsCalculationService.cs#L475) A test explicitly requires that exclusion. [ClassResultsCalculationServiceTests.cs:97](../../dotnet/tests/Pencil2.Application.Tests/Grades/ClassResultsCalculationServiceTests.cs#L97)

The student profile performs no equivalent filtering before calculating averages. [StudentProfileQuery.cs:101](../../dotnet/src/Pencil2.Application/Profile/StudentProfileQuery.cs#L101) Issuance snapshots then inherit those profile averages. [AcademicGradingSnapshot.cs:91](../../dotnet/src/Pencil2.Application/Issuance/AcademicGradingSnapshot.cs#L91)

**Impact:** when excluded exam-grade rows exist, the profile and issued calculation snapshot can disagree with official class/council results.

The intended domain rule is not fully resolved. Reference data excludes regional, national, and unified-local exam coefficients, but that does not by itself settle whether exam-marker grade rows should be excluded from profile averages. [Reference-data decision 7](../school-reference-data-2025-26(1).md#L661)

**Deepening direction:** first confirm the intended rule, then introduce one grade-eligibility module consumed by profile, class/council calculation, and issuance. Add parity tests using identical grade records across all three paths.

### 3. Medium — Import Center is an orchestration hub rather than a presentation module

`ImportCenterViewModel` directly references Infrastructure audit types, holds 26 stored dependencies, and has a 28-parameter constructor. [ImportCenterViewModel.cs:30](../../dotnet/src/Pencil2.App/ImportCenter/ImportCenterViewModel.cs#L30) · [ImportCenterViewModel.cs:103](../../dotnet/src/Pencil2.App/ImportCenter/ImportCenterViewModel.cs#L103) It also knows pipeline extension mechanics through `_pipeline.Committers`. [ImportCenterViewModel.cs:710](../../dotnet/src/Pencil2.App/ImportCenter/ImportCenterViewModel.cs#L710)

Preview/commit state, stale-token handling, batch loops, absences, FET correction, clearing, and maintenance workflows are spread across the view-model and its partial classes.

This is largely a known roadmap gap rather than an accidental regression. [ADR-0001](../adr/0001-import-boundary-and-raw-row-provenance.md#L3) explicitly targets typed canonical envelopes and UI decoupling, and states that these are target decisions rather than implemented behavior.

**Deepening direction:** extract a headless `ImportWorkflowSession` and a small `ImportMaintenance` module. Keep prompts, selection, and presentation in WPF. The workflow can retain private internal seams without exposing readers, committers, and dictionary metadata to the UI.

### 4. Medium, mostly latent — several interfaces make required behavior optional or fail open

Examples include:

- `ImportPipeline` accepts an optional guard and substitutes a permissive calendar guard when omitted. [ImportPipeline.cs:284](../../dotnet/src/Pencil2.Application/ImportCenter/ImportPipeline.cs#L284) · [ImportPipeline.cs:314](../../dotnet/src/Pencil2.Application/ImportCenter/ImportPipeline.cs#L314)
- `AuthorizedPrepareAsync` and the other `Authorized*` issuance methods default to forwarding without authorization. [ICalculationIssuanceStore.cs:93](../../dotnet/src/Pencil2.Application/Issuance/ICalculationIssuanceStore.cs#L93)
- `IGradeStore` combines queries, writes, import lookup, teacher resolution, reassignment, and eligibility. Defaults can load all rows to count, report no import cells, or discard undo evidence. [GradeStore.cs:126](../../dotnet/src/Pencil2.Application/Grades/GradeStore.cs#L126)
- `DbContextLease.Context` makes the concrete EF context part of a public Infrastructure type. Current references are confined to Infrastructure, but the seam permits leakage. [DbContextLease.cs:22](../../dotnet/src/Pencil2.Infrastructure/Data/DbContextLease.cs#L22)

Production composition currently supplies the real guard, and the EF issuance adapter overrides the authorized methods with explicit entitlement checks. [EfCalculationIssuanceStore.cs:19](../../dotnet/src/Pencil2.Infrastructure/Repositories/EfCalculationIssuanceStore.cs#L19) These are therefore latent composition risks, not confirmed production bypasses.

**Deepening direction:** require policy dependencies in production-facing constructors, inject explicit test adapters, remove lossy defaults, split persistence ports by role, and keep the EF context private to Infrastructure.

### 5. Medium — transaction ownership and pre-commit effects are implicit

`IUnitOfWork` promises that several writes commit or roll back together. [IUnitOfWork.cs:8](../../dotnet/src/Pencil2.Application/Data/IUnitOfWork.cs#L8) Its EF adapter opens and commits the transaction but never calls `SaveChanges`. [EfUnitOfWork.cs:22](../../dotnet/src/Pencil2.Infrastructure/Data/EfUnitOfWork.cs#L22)

Import committers save through their own dependencies, while the pipeline uses the void unit overload and a private control-flow exception to communicate refusal. [ImportPipeline.cs:890](../../dotnet/src/Pencil2.Application/ImportCenter/ImportPipeline.cs#L890)

FET import also publishes `NotifyExternalModification` before the surrounding transaction commits. [FetTimetableCommitter.cs:159](../../dotnet/src/Pencil2.Application/ImportCenter/Fet/FetTimetableCommitter.cs#L159)

Nested units currently join correctly, so no split transaction was observed. However, callers must understand an unwritten persistence convention, and a later rollback can leave external observers believing a change succeeded.

**Deepening direction:** make the pipeline the explicit persistence owner, save once before correction validation and commit, use the result-returning unit overload, and publish notifications only after successful commit.

### 6. Medium — preview success does not guarantee a usable stage

A stale destination revision returns `true` with an unregistered token. [ImportStageStore.cs:164](../../dotnet/src/Pencil2.Application/ImportCenter/ImportStageStore.cs#L164) The pipeline still constructs a successful `ImportPreview`. [ImportPipeline.cs:635](../../dotnet/src/Pencil2.Application/ImportCenter/ImportPipeline.cs#L635)

Commit also accepts a stage when neither source nor companion integrity metadata exists. [ImportPipeline.cs:1259](../../dotnet/src/Pencil2.Application/ImportCenter/ImportPipeline.cs#L1259) An existing test codifies successful preview followed by `StageExpired` at commit after context invalidation. [ImportStageTokenTests.cs:702](../../dotnet/tests/Pencil2.Application.Tests/ImportCenter/ImportStageTokenTests.cs#L702)

Additionally, the public `RegisterStageForTesting` helper bypasses readers, hashing, preflight, and real preview. [ImportPipeline.cs:1327](../../dotnet/src/Pencil2.Application/ImportCenter/ImportPipeline.cs#L1327)

**Deepening direction:** return an explicit stale/expired preview failure with no token, require trustworthy integrity metadata before staging, and move test registration behind test-only internals or a fixture. Tests should cross the same preview seam as production callers.

### 7. Medium — issuance verification exists in two implementations

The issuance-history view-model computes SHA-256, deserializes, and validates frozen headers. [StudentProfileIssuanceHistoryViewModel.cs:204](../../dotnet/src/Pencil2.App/StudentProfile/StudentProfileIssuanceHistoryViewModel.cs#L204) The EF adapter independently repeats the same verification before persistence. [EfCalculationIssuanceStore.cs:196](../../dotnet/src/Pencil2.Infrastructure/Repositories/EfCalculationIssuanceStore.cs#L196)

Both implementations are currently careful, but their correctness and future changes are not local to one module.

**Deepening direction:** extract a non-WPF `IssuanceSnapshotVerifier` that returns a typed verification result. Let UI and persistence consume the same seam.

### 8. Medium, conditional — the legacy Electron importer exposes a shallow, permissive run seam

`IImportTarget` exposes table names, columns, row dictionaries, transaction commands, and schema-derived column kinds. [IElectronDbImporter.cs:72](../../dotnet/src/Pencil2.Infrastructure/Importer/IElectronDbImporter.cs#L72) The importer commits and then performs required grade/absence derivations best-effort in separate contexts. [ElectronDbImporter.cs:171](../../dotnet/src/Pencil2.Infrastructure/Importer/ElectronDbImporter.cs#L171)

No production App invocation was found; the interface is registered in Infrastructure and referenced by the importer implementation. [ServiceCollectionExtensions.cs:142](../../dotnet/src/Pencil2.Infrastructure/Data/ServiceCollectionExtensions.cs#L142) Exposure therefore depends on an external or tooling caller. The design nevertheless asks that caller to understand raw schema mechanics and post-commit repair behavior.

**Deepening direction:** replace it with one typed, authorized run operation that validates destination data school years and education cycles before opening the transaction and returns a structured outcome. Include derivations in the transaction or record durable repair attempts.

## Lower-risk seams

- Same-page navigation returns before leave guards and `Navigated`. [Navigation.cs:460](../../dotnet/src/Pencil2.App/Navigation/Navigation.cs#L460) Dirty same-page production reachability was not proven, but it deserves a regression test.
- The static `PrintDialog` seam is not exercised directly by tests; only its callback-based inner method is. [FlowDocumentPrintHelper.cs:32](../../dotnet/src/Pencil2.App/Common/Documents/FlowDocumentPrintHelper.cs#L32)
- Authorization architecture tests infer read behavior from method-name prefixes plus `[ReadOnlyOperation]`. [ApplicationAuthorizationArchitectureTests.cs:19](../../dotnet/tests/Pencil2.Application.Tests/Architecture/ApplicationAuthorizationArchitectureTests.cs#L19) This is useful enforcement, but naming remains a convention rather than a type-level guarantee.

## Recommended deepening sequence

1. Close the lifecycle and academic-policy bypass; add command-versus-restore exclusion tests.
2. Resolve grade eligibility and unify profile, class/council, and issuance calculations.
3. Make policy dependencies mandatory and remove fail-open or lossy interface defaults.
4. Make transaction persistence ownership explicit and move external notifications after commit.
5. Extract the headless import workflow and progress toward ADR-0001's typed envelopes.
6. Consolidate issuance verification, then address navigation and print seams.

## ADR alignment

No direct conflict with the accepted ADRs was found.

- The lifecycle recommendation preserves D-RF16's App-owned gate. It deepens the App composition seam rather than moving App types into Infrastructure.
- Import Center deepening advances [ADR-0001](../adr/0001-import-boundary-and-raw-row-provenance.md#L3), which remains an accepted target architecture with implementation in progress.
- Raw evidence retention under [ADR-0002](../adr/0002-import-attempt-lifecycle-and-raw-retention.md#L3) remains proposed and disabled. This review does not assume it is active.
- No ADR resolves the grade-eligibility parity question in Finding 2; that requires an explicit domain decision before implementation.

## Verification

### Review method

- Read-only inspection of production code, ADRs, domain guidance, and existing tests.
- Findings were traced through production callers and composition, not inferred from project names or comments alone.
- No source files were modified for this review.

### Test baseline

A fresh Release run completed successfully on 2026-11-23:

```text
dotnet test Pencil2.sln --no-restore -c Release
```

| Test project | Passed | Failed | Skipped |
|---|---:|---:|---:|
| `Pencil2.Domain.Tests` | 254 | 0 | 0 |
| `Pencil2.Application.Tests` | 2,148 | 0 | 0 |
| `Pencil2.Infrastructure.Tests` | 1,201 | 0 | 0 |
| `Pencil2.App.Tests` | 1,591 | 0 | 0 |
| **Total** | **5,194** | **0** | **0** |

These tests establish a strong baseline, but they do not currently prove the missing lifecycle exclusion, grade-policy parity, or fail-open interface guarantees identified above.
