# Sol review and executed preview validation

Date: 2026-11-05. Latest Pulse source was reviewed after its terminal delivery. Sol retains review/build ownership; no paid implementation delegate was used.

## Review corrections

`ProfilePrintPreviewViewer.OnPrintCommand` now directs the real viewer's routed Print command and public Print method into the same coordinator as the button. `ProfilePrintPreviewController` links submissions to the window lifetime. The coordinator checks cancellation before the native dialog and revalidates the frozen frame after that dialog, before external submission. Missing coordinator has no unmanaged printing fallback. Submission wording describes queue handoff, and a post-handoff database failure retains prepared/uncertain evidence.

Parent fixed two small lifetime edges: late Print requests after closing/disposal are ignored, and closing an already disposed controller does not call its disposed cancellation source. Added two cases using the real viewer/command route to retain this behavior.

Parent corrected the new WPF tests to read dependency properties on their dispatcher, moved their helper cancellation token last, and positioned test windows offscreen without taskbar/focus activation. These changes preserve the actual command/window lifecycle assertions. No real printer is invoked; external printing remains an adapter fake.

## Executed checks

```powershell
dotnet build dotnet/Pencil2.sln -c Release --no-restore -m:1 -warnaserror -v:q
```

Passed, 0 warnings/errors after mechanical compile repairs in active absence/package test files (separately recorded in parent-mechanical-build-review.md).

```powershell
dotnet test dotnet/tests/Pencil2.App.Tests/Pencil2.App.Tests.csproj -c Release --no-restore -m:1 -warnaserror --filter 'FullyQualifiedName~StudentProfile' -v:q
```

Passed: **95**, failed: **0**, skipped: **0**, duration 12 seconds. This normal build includes the new real WPF preview routes/lifetime cases, coordinator tests, immutable history selection tests, and three coordinator/migrated-EF integration cases. The handoff test boundary is the fake printer adapter, not an actual OS printer or physical delivery. Plain migrated temporary SQLite is intentional for these three App integration cases; production encryption plumbing is unchanged.

The first combined Infrastructure FET/issuance run had 30 passes and 3 failures out of 33. One was an issuance test expecting one history record after explicitly preparing two. Parent changed it to compare the exact two prepared IDs, preserving cross-cycle refusal assertions. Two FET fixture assertions confused document teacher identity with existing annual alias ownership. Those are separate from print behavior; a later added FET adversarial case exposed a real production defect, tracked in 18-sol-postvalidation-review.md.

The focused rerun after those three fixture repairs passed all three previously failing cases. The additional FET case still fails pending its production repair.

```powershell
dotnet test dotnet/tests/Pencil2.Infrastructure.Tests/Pencil2.Infrastructure.Tests.csproj -c Release --no-restore -m:1 -warnaserror --filter 'FullyQualifiedName~CalculationIssuanceMigrationAndStorageTests' --logger 'console;verbosity=normal' -v:q
```

Full migrated issuance class passed: **7**, failed: **0**, skipped: **0**, 9 seconds. Includes upgrade from0022, all-frozen-field immutability/soft delete, concurrent terminal transition, authorized history partition/attribution, historical append and full lifecycle.

## Acceptance limits

The two preview-route/lifetime findings in 20-sol-review.md have production source and actual passing App coverage, with the seven migrated storage cases also passing. Whole-feature acceptance is not inferred from these filters: integration with other active adapters, remaining maintenance scope24 and final normal solution suites remain required. No skip, guard bypass, source override, live database edit, commit or push was used.
