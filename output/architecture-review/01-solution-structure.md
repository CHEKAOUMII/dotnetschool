# 01 — Solution Structure & Layering

## Verdict

The project graph is a clean, acyclic implementation of the documented clean-architecture target: Domain has zero references, Application references only Domain, Infrastructure references Domain + Application (implements Application-declared ports), Pencil2.UI is a dependency-free WPF control library, and Pencil2.App is the sole composition root. No EF Core, WPF, WebView2, Serilog or `Pencil2.Infrastructure` type leaks into Domain or Application (source grep, whole-project scan). The boundaries are therefore real at compile time, but their *edges* are under-governed: there is no architecture test for layer purity, several build/solution declarations are stale or inconsistent, and the Domain layer is a thin data-bag layer that pushes business policy into Application. None of the structural issues is a P0; the highest-value fixes are governance and drift cleanup.

## Architecture as built

`dotnet/Pencil2.sln` contains 5 src projects, 4 test projects, and 1 tool project (`dotnet sln Pencil2.sln list`; Pencil2.sln:5-28). Target frameworks: `net10.0` for Domain/Application, `net10.0-windows` for Infrastructure/UI/App and all tests (csproj `TargetFramework` lines). Infrastructure is Windows-only because it calls `ProtectedData.Protect/Unprotect` (`Pencil2.Infrastructure/Encryption/DatabaseKeyManager.cs:978,981`); it does not use WPF.

```mermaid
graph BT
  D["Pencil2.Domain<br/>net10.0 · 0 refs · no InternalsVisibleTo"]
  A["Pencil2.Application<br/>net10.0 · → Domain"]
  I["Pencil2.Infrastructure<br/>net10.0-windows · → Domain, Application"]
  U["Pencil2.UI<br/>net10.0-windows · 0 refs · → nothing"]
  S["Pencil2.App (WinExe)<br/>net10.0-windows · → all four projects"]
  A --> D
  I --> D
  I --> A
  S --> D
  S --> A
  S --> I
  S --> U
  T1["App.Tests → App + UI"] --> S
  T2["Application.Tests → Application"] --> A
  T3["Domain.Tests → Domain"] --> D
  T4["Infrastructure.Tests → Infrastructure + probe"] --> I
```

This matches the design doc's dependency rule for offline standalone apps ("Arrows … always point toward Core"; `dotnet-desktop-architecture-revised.md:74-81`) and the READMEs' "five distinct C# projects" / "clean architecture principles" (`dotnet/src/README.md:4-11`). The `Infrastructure → Application` edge is intentional (ports declared in Application, e.g. `Pencil2.Application/Data/IUnitOfWork.cs`, implemented in Infrastructure), not a backward reference. The 2026-11-03 review's P0 build break (duplicate Timetable declarations) appears resolved: no duplicate `ITimetableQuery`/`TimetableViewKind` declarations remain in `TimetableViewModel.cs`.

## Findings

| ID | Sev | Finding | Evidence (file:line) | Recommendation |
|---|---|---|---|---|
| S1 | P2 | Layer purity is enforced only by project references, not by a guard. A future `PackageReference` to EF Core/WPF in Domain or Application would compile silently; the existing architecture tests cover MVVM, module availability, XAML, logging and authorization only, not dependency direction. | `dotnet/tests/Pencil2.App.Tests/Architecture/` contains 5 files (no layer test); `tests/Pencil2.Application.Tests/Architecture/ApplicationAuthorizationArchitectureTests.cs:17`; boundaries verified by grep only | Add a cheap source/reference test asserting Domain/Application source contains no `Microsoft.EntityFrameworkCore`, `System.Windows`, `Pencil2.Infrastructure`, `QuestPDF` or `WebView2` tokens, and that their csproj have no such PackageReference. |
| S2 | P2 | Composition root leaks persistence concerns. App directly uses EF Core and `Pencil2DbContext` for migrations, backfills, key/identity seeding, not just DI wiring; schema evolution logic now lives in two layers. | `Pencil2.App/Startup/StartupCoordinator.cs:4,38,137,150,222,247`; `Services/AppComposition.cs:5,55,60`; `Services/ReferenceDataComposition.cs:3,23,31` | Extract an Application port (e.g. `IDatabaseBootstrapper`, `IReferenceDataSeeder`) implemented in Infrastructure; leave `StartupCoordinator` with gates/backup/host orchestration only. |
| S3 | P2 | Domain is effectively anemic and contains framework leakage. 55 Domain `.cs` files (~3.2k nonblank C# lines) expose ~575 `public { get; set; }` properties versus ~40k lines in Application; EF data annotation `[NotMapped]` and Arabic/hex UI concerns sit in Domain types. Most business rules live in Application services. | `Pencil2.Domain/Grading/StageRuleEntities.cs:4,134` (`using System.ComponentModel.DataAnnotations.Schema`, `[NotMapped]`); `Absences/AbsenceDay.cs:12-25` (settable persistence row); prior reviews `docs/reviews/layered-review-2026-11-03.md:125-144` (still open) | Remove the EF annotation and UI/color/label mappings from Domain; progressively enrich the highest-risk aggregates (`GradeRecord`, year calendar) with value objects/factories so invalid states are unrepresentable. |
| S4 | P2 | Tool projects are not part of the solution, contradicting docs. `dotnet sln list` includes only `ImportBatchCrashProbe`; `NavPerf` (which references the whole App) and `PdfSpike` (which references QuestPDF) are absent, so CI never builds them. `GoldenGen` has only a README; `SyntheticDb` is a Node.js tool. | `Pencil2.sln:27` vs `tools/NavPerf/NavPerf.csproj:1-22`, `tools/PdfSpike/PdfSpike.csproj:1-15`; `dotnet/README.md:8` claims these tools are part of the area | Add both .NET tool projects to the solution (or an explicitly documented `tools.sln`), and correct the README to say which tools are in the main build. |
| S5 | P3 | Stale `InternalsVisibleTo`: `DocumentOutputIntegrationProof` is granted internals access by App but no such project/assembly exists anywhere in the repo. | `Pencil2.App/Pencil2.App.csproj:36` (single occurrence repo-wide) | Remove the entry, or add the missing integration-harness project to the solution if it was intended to ship. |
| S6 | P3 | UI-layer responsibility is split: `Pencil2.UI` is the stated home of reusable converters (`Pencil2.UI/Converters/`), yet App defines its own WPF `IValueConverter`s that consume UI theming helpers and Application types. | `Pencil2.UI/README.md:34`; `Pencil2.App/Common/SharedConverters.cs:6-10,18,59` | Move genuinely reusable converters into `Pencil2.UI/Converters` (UI already has zero project refs, so it cannot take an Application dependency — keep grade-band math in a shared pure helper) or document why these are App-local. |
| S7 | P3 | Solution folder organization is inconsistent: only `Pencil2.UI` and `ImportBatchCrashProbe` are nested under the `src`/`tools` solution folders; the other four src projects and all four test projects sit at solution root, and no `tests` solution folder exists. | `Pencil2.sln:21,25,79-82` (only two `NestedProjects` entries) | Nest all projects consistently (src/tests/tools) so the solution view matches the folder layout in the READMEs. |
| S8 | P3 | x64 is a publish-time decision only. No project declares `PlatformTarget`, `Platforms` or `RuntimeIdentifiers`; solution configurations are `Any CPU`; `win-x64`, self-contained and ReadyToRun appear only in the publish profile. Native SQLCipher/WebView2 dependencies make Release behavior differ from dev builds. | `Pencil2.sln:30-33`; all five src csproj `PropertyGroup`s; `Pencil2.App/Properties/PublishProfiles/win-x64.pubxml:5,7,9-12`; `README.md:7` claims "Windows x64 release" | Set `<PlatformTarget>x64</PlatformTarget>` (and optionally `<RuntimeIdentifiers>win-x64</RuntimeIdentifiers>`) in `Directory.Build.props` so every build matches the shipped architecture. |
| S9 | P3 | Build-toolchain drift remains open from earlier reviews: `global.json` uses `rollForward: latestFeature` with SDK 10.0.100, and `Version` is hardcoded to `0.1.0`. | `dotnet/global.json:3-5`; `dotnet/Directory.Build.props:13`; `docs/reviews/layered-review-2026-11-03.md:517-523` | Pin `latestPatch` (or document the intent) and move versioning to CI/MinVer with `InformationalVersion` surfaced in About. |

## Strengths

- **Acyclic, correctly directed graph** with no upward references and no leaked infrastructure/UI types in the two inner projects (verified by csproj reads + source greps); UI has **zero** project references (`Pencil2.UI.csproj:1-14`).
- **Ports/adapters separation is real**: Application declares `IUnitOfWork` and repository/store interfaces; Infrastructure implements them; App is the only composition root (`Pencil2.Application/Data/IUnitOfWork.cs`; `Pencil2.App/Services/AppComposition.cs`).
- **Strong build hygiene**: nullable, `TreatWarningsAsErrors`, .NET analyzers `Recommended`, `EnforceCodeStyleInBuild`, deterministic builds, source revision in informational version, conditional CI build (`Directory.Build.props:4-15`), central package management with transitive CVE pinning (`Directory.Packages.props:4-5,26-29`).
- **Single TFM per project** — no multi-targeting entanglement; Windows dependency is isolated to Infrastructure/UI/App and tests.
- **Mechanical quality gates exist** (MVVM, module-availability drift, authorization, XAML, token-parity, composition tests: `tests/Pencil2.App.Tests/Architecture/*`, `CompositionTests.cs:17`), and earlier reviews' P0 duplicate-declaration build break is gone.

## Top recommendations (ordered, concrete)

1. Add a **layer-purity architecture test** (S1) in `Pencil2.Application.Tests` that scans Domain/Application sources and csproj files for forbidden EF/WPF/Infrastructure tokens; wire it into the existing test suite.
2. Introduce **`IDatabaseBootstrapper` / `IReferenceDataSeeder` ports** and move migrations/backfills/seed calls out of `StartupCoordinator`, `AppComposition` and `ReferenceDataComposition` into Infrastructure (S2).
3. Reconcile the **solution/tool drift** (S4, S5, S6): add NavPerf/PdfSpike to the solution or document them as out-of-band, delete or create the `DocumentOutputIntegrationProof` IVT target, fix `dotnet/README.md:8`.
4. Start **Domain enrichment** (S3): remove `[NotMapped]` and UI/color labels from Domain, then add typed value objects for `SchoolYear`, `CycleCode`, `Grade` on the highest-traffic entities.
5. Align **build declarations** (S7, S8, S9): nest solution folders, set x64 centrally, and pin SDK/version policy; document any intentional divergence.

## Open questions

- Is `DocumentOutputIntegrationProof` an abandoned harness or a planned project? Its only trace is the IVT entry (S5).
- Are NavPerf/PdfSpike intentionally excluded from CI (e.g. expensive WPF/perf tooling), or accidental omissions? (S4)
- Should Infrastructure remain `net10.0-windows` for its single DPAPI call, or should DPAPI be isolated behind a small Windows adapter so Infrastructure and its tests can target plain `net10.0` (`DatabaseKeyManager.cs:978-981`)?
- Why does Domain alone lack an `InternalsVisibleTo` for `Pencil2.Domain.Tests`, unlike the other four src projects (`Pencil2.Domain.csproj:1-5` vs `Pencil2.Application.csproj:13`)?
- Is `Any CPU` for dev builds deliberate given the x64-only publish profile (S8)?
