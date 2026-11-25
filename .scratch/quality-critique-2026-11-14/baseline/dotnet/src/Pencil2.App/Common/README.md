# Common

## Overview

Shared UI infrastructure providing exception triage, user confirmation prompts, print preview generation, value converters, and MVVM utilities across Pencil2.App (`Pencil2.App.Common`).

## Interface

- `[ExceptionTriage.cs:ExceptionTriage]` — `public static class ExceptionTriage` exposing `IsRecoverable(Exception exception)`.
- `[IUserPrompts.cs:IUserPrompts]` — `public interface IUserPrompts` exposing modal dialog prompts.
- `[PrintPreviewService.cs:PrintPreviewRequest]` — `public sealed record PrintPreviewRequest(...)`.
- `[PrintPreviewService.cs:PrintPreviewOutcome]` — `public sealed record PrintPreviewOutcome(bool Ok, string? Error, byte[]? Pdf = null)`.
- `[PrintPreviewService.cs:PrintPreviewService]` — `public sealed class PrintPreviewService` exposing `PreviewListAsync`.
- `[SharedBlocksComposition.cs:SharedBlocksComposition]` — `public static class SharedBlocksComposition`.
- `[SharedConverters.cs:GradeColorConverter]` — `public sealed class GradeColorConverter : IValueConverter`.
- `[SharedConverters.cs:GenderLabelConverter]` — `public sealed class GenderLabelConverter : IValueConverter`.

## Invariants

- `[ExceptionTriage.cs:ExceptionTriage.IsRecoverable]` — Enforces non-null exception (`ArgumentNullException.ThrowIfNull`); deems an exception recoverable when classified as any kind other than `ErrorKind.Unexpected`.
- `[PrintPreviewService.cs:PrintPreviewService.PreviewListAsync]` — Rejects print preview generation when rows collection is empty.

## Side Effects

- `[PrintPreviewService.cs:PrintPreviewService.PreviewListAsync]` — Invokes report renderer to produce in-memory PDF byte buffers.

## Subdirectories & Boundaries

- Errors: [Errors](./Errors/README.md) — Exception triage, classification, and localized user-error presentation.
- Mvvm: [Mvvm](./Mvvm/README.md) — View-model bases, busy scope tracking, debouncers, and command error aggregation sinks.
- Session: [Session](./Session/README.md) — Session-level service contracts for destination switching, cycle selection, and active year management.

## Verification

- Run: `dotnet test dotnet/tests/Pencil2.App.Tests/Pencil2.App.Tests.csproj`
