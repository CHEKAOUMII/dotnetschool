# Sol review — print issuance return

Date: 2026-11-05. Pulse's return contains real scoped changes and honestly reports no compiled App/tests or executed tests. Sol reviewed the retained source and the five-file wave delta. Key injection after the dialog and masking unverified calculation detail are useful;20 is not yet accepted.

## Required production-boundary fixes

**P1 — the WPF viewer has an unrecorded print route.** StudentProfilePrintService.cs:97 creates a normal FlowDocumentPageViewer. Only the separate Button.Click at103 enters the submission gate/coordinator. There is no command interception/override anywhere in the profile preview. The base viewer registers ApplicationCommands.Print with Ctrl+P and routes it to OnPrintCommand; FlowDocumentPageViewer's implementation opens its own printer dialog and writes the paginator. A user focused in the preview can therefore print without durable preparation, session revalidation or the prepared issuance key, including after the custom button has been disabled. This is an actual supported UI route, not a hypothetical hostile internal caller. Route the viewer's command/public Print path through the same recorded submission function and gate, or disable the unmanaged route while preserving the supported button. A parent-only bubbling command binding may lose to the child's class handler; verify the actual rendered viewer/command route. Do not open a real printer dialog in tests.

Primary-source verification: [WPF DocumentViewerBase command registration and dispatch](https://github.com/dotnet/wpf/blob/main/src/Microsoft.DotNet.Wpf/src/PresentationFramework/System/Windows/Controls/Primitives/DocumentViewerBase.cs#L1327), [FlowDocumentPageViewer print implementation](https://github.com/dotnet/wpf/blob/main/src/Microsoft.DotNet.Wpf/src/PresentationFramework/System/Windows/Controls/SinglePageViewer.cs#L574), [Microsoft API documentation](https://learn.microsoft.com/en-us/dotnet/api/system.windows.controls.flowdocumentpageviewer.onprintcommand?view=windowsdesktop-10.0). Framework behavior was read, not exercised against a live printer.

**P1 — closing the preview does not cancel an in-flight submission.** ShowPreviewAsync captures only its caller's ct. The created Window has no Closed/Closing lifetime hook. If the user closes the preview during an awaited database preparation while the profile page remains open, the continuation can revalidate the unchanged actor/session, open a print dialog and submit after that preview has closed. Bind the actual window lifetime to the submission and gate; recheck closure after each await, before native dialog and before external handoff. A post-spool close must retain honest submitted/uncertain evidence rather than inventing rollback. Add an actual preview-lifetime regression with deferred preparation, not just an isolated gate test.

## Missing evidence to close the ticket

The double-click test exercises ProfilePreviewSubmissionGate directly, and history masking is only VM/XAML inspected. Add a small production preview-construction seam used by ShowPreviewAsync so WpfTestApp can operate the real viewer/button/close path without opening physical printer dialogs. Cover print command routing, duplicate requests, closure during preparation, stale context, button/result feedback, and the real history detail visibility on corrupt selection. Keep the current frozen snapshot/key and useful historical/blank/legacy/provisional behavior.

Add one focused coordinator+real EF store migrated temporary-database scenario asserting preparation precedes the fake printer, submitted stored state/hash/headers match the captured output, and a cancel/failure leaves truthful state. The report's claimed need for a new App.Tests→Infrastructure project reference is not established: App already references Infrastructure and App.Tests references App; TestHost already imports Pencil2.Infrastructure.Encryption. Use existing transitive references/fixtures if available. Do not add dependencies or suppress warnings merely to obtain this evidence.

## Documentation corrections

- The report says EF per-connection encryption plumbing does not exist. It DOES: Pencil2DbContextFactory.cs contains SqlitePragmaInterceptor with ApplyKeyAndPragmas/ApplyKeyAndPragmasAsync and an encryptionEnabled constructor parameter. GradeCorrectionIntegrationTests uses this encrypted factory. Plain SQLite in the issuance fixture is a chosen test boundary, not absence of production encryption. No new encryption engine is requested.
- Do not describe the five-file wave as changing no production code paths: the coordinator order and history presentation changed. Say no unrelated paths/schema changed.
- Store-level document/data-year equality being delegated to the actual App preview boundary is not by itself a new defect. Preserve the verified caller contract and header/hash checks; do not invent a second policy or rewrite legacy evidence just to satisfy a hypothetical bypass.

## Current parent verification

After Pulse released build ownership, Sol ran `dotnet build dotnet/Pencil2.sln -c Release --no-restore -m:1 -warnaserror -v:q` once: FAILED,0 warnings/47 errors,19.81s. Errors remain in18's FET plan/scope (argument order, braces, CA1859) and22's absence store imports. No App/test assembly or new20 tests were built/executed. Do not use pre-Luna artifacts as verification.18/22 retain ownership of those fixes.

Next20 continuation is a new bounded free-model implementation. Sol keeps review/validation responsibility. Parent owns shared build launches now; implementation lanes should finish source/tests without concurrent dotnet runs until explicitly coordinated. No whole03/17/20 or feature acceptance is claimed.
