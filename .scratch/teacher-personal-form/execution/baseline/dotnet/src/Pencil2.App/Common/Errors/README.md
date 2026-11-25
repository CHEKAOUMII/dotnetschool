# Common.Errors

## Overview

Provides exception triage, classification, failure key definitions, and localized presentation for user-facing errors in Pencil2.App (`Pencil2.App.Common.Errors`).

## Interface

- `[ErrorClassifier.cs:ErrorKind]` — `public enum ErrorKind` (`Cancelled`, `Expected`, `Known`, `Unexpected`).
- `[ErrorClassifier.cs:ErrorClassification]` — `public sealed record ErrorClassification(ErrorKind Kind, Exception Root, string? MessageKey)`.
- `[ErrorClassifier.cs:ErrorClassifier]` — `public static class ErrorClassifier` exposing `Classify(Exception exception)`.
- `[ErrorPresenter.cs:ErrorPresenter]` — `internal static class ErrorPresenter` exposing `Present(Exception exception, ILocalizer localizer, Serilog.ILogger logger, Func<string> newErrorId)`.
- `[KnownFailureKeys.cs:KnownFailureKeys]` — `public static class KnownFailureKeys` defining string constants for storage, concurrency, failure reference, and dialog title localization keys.
- `[UserError.cs:UserError]` — `public sealed record UserError(ErrorKind Kind, string Message, MessageSeverity Severity, string? ErrorId, string ReferenceSuffix)`.

## Invariants

- `[ErrorClassifier.cs:ErrorClassifier.Classify]` — Requires non-null `exception` via `ArgumentNullException.ThrowIfNull(exception)`.
- `[ErrorClassifier.cs:ErrorClassifier.Classify]` — Recursively flattens `AggregateException` (classifies as `ErrorKind.Cancelled` when all non-empty inner exceptions are cancellations, otherwise unwraps to the first non-cancellation exception) and unwraps `TargetInvocationException.InnerException`.
- `[ErrorClassifier.cs:ErrorClassifier.Classify]` — Maps `OperationCanceledException` to `ErrorKind.Cancelled` and `UserFacingException` to `ErrorKind.Expected`.
- `[ErrorClassifier.cs:ErrorClassifier.Classify]` — Traverses `InnerException` chains to map database failures via `DbFailureClassifier.Classify`, `UnauthorizedAccessException` to `KnownFailureKeys.FileAccessDenied`, and `IOException` HResults (32/33 to `KnownFailureKeys.FileInUse`, 39/112 to `KnownFailureKeys.DiskFull`).
- `[ErrorPresenter.cs:ErrorPresenter.Present]` — Requires non-null parameters (`ArgumentNullException.ThrowIfNull`).
- `[ErrorPresenter.cs:ErrorPresenter.Present]` — Resolves `ErrorKind.Expected` via `Errors.{Code}` (formatted with `UserFacingException.Arguments` when present), falling back to `root.Message` and then `"ErrorUnexpected"`; appends localized `KnownFailureKeys.Reference` suffix using `newErrorId()` for `ErrorKind.Known` and `ErrorKind.Unexpected`.

## Side Effects

- `[ErrorPresenter.cs:ErrorPresenter.Present]` — Emits structured diagnostic messages to `Serilog.ILogger` (`Information` for `Expected`, `Error` with exception and `ErrorId` for `Known` and `Unexpected`).

## Verification

- Run: `dotnet test dotnet/tests/Pencil2.App.Tests/Pencil2.App.Tests.csproj`
