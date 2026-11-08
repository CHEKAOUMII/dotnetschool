# Common.Errors

## Overview

Provides exception triage, classification, failure key definitions, and localized presentation for user-facing errors in Pencil2.App (`Pencil2.App.Common.Errors`).

## Interface

- `[ErrorClassifier.cs:ErrorKind]` — `public enum ErrorKind` (`Cancelled`, `Expected`, `Known`, `Unexpected`).
- `[ErrorClassifier.cs:ErrorClassification]` — `public sealed record ErrorClassification(ErrorKind Kind, Exception Root, string? MessageKey)`.
- `[ErrorClassifier.cs:ErrorClassifier]` — `public static class ErrorClassifier` exposing `Classify(Exception exception)`.
- `[ErrorPresenter.cs:ErrorPresenter]` — `internal static class ErrorPresenter` exposing `Present(Exception exception, ILocalizer localizer, Serilog.ILogger logger, Func<string> newErrorId)` and `ResolveExpectedMessage(Exception ex, ILocalizer localizer)`.
- `[KnownFailureKeys.cs:KnownFailureKeys]` — `public static class KnownFailureKeys` defining string constants for storage, concurrency, and I/O failure keys.
- `[UserError.cs:UserError]` — `public sealed record UserError(ErrorKind Kind, string UserMessage, MessageSeverity Severity, string? ErrorId, string Detail)`.

## Invariants

- `[ErrorClassifier.cs:ErrorClassifier.Classify]` — Requires non-null `exception` via `ArgumentNullException.ThrowIfNull(exception)`.
- `[ErrorClassifier.cs:ErrorClassifier.Classify]` — Recursively flattens `AggregateException` (classifies as `ErrorKind.Cancelled` when all non-empty inner exceptions are cancellations, otherwise unwraps to the first non-cancellation exception) and unwraps `TargetInvocationException.InnerException`.
- `[ErrorClassifier.cs:ErrorClassifier.Classify]` — Maps `OperationCanceledException` to `ErrorKind.Cancelled` and `UserFacingException` to `ErrorKind.Expected`.
- `[ErrorClassifier.cs:ErrorClassifier.Classify]` — Traverses `InnerException` chains to map database failures via `DbFailureClassifier.Classify`, `UnauthorizedAccessException` to `KnownFailureKeys.FileAccessDenied`, and `IOException` HResults (32/33 to `KnownFailureKeys.FileInUse`, 39/112 to `KnownFailureKeys.DiskFull`).
- `[ErrorPresenter.cs:ErrorPresenter.Present]` — Requires non-null parameters (`ArgumentNullException.ThrowIfNull`).
- `[ErrorPresenter.cs:ErrorPresenter.Present]` — Formats `ErrorKind.Unexpected` with an 8-character uppercase hexadecimal identifier and logs at error level.

## Side Effects

- `[ErrorPresenter.cs:ErrorPresenter.Present]` — Emits structured diagnostic messages to `Serilog.ILogger` (`Information` for expected, `Warning` for known, `Error` for unexpected).

## Verification

- Run: `dotnet test dotnet/tests/Pencil2.App.Tests/Pencil2.App.Tests.csproj`
