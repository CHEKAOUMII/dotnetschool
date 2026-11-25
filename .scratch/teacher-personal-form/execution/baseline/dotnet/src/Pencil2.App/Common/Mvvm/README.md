# Common.Mvvm

## Overview

Provides MVVM building blocks including page view-model base abstractions, busy-state tracking, dirty-state tracking, debouncing, and command error reporting (`Pencil2.App.Common.Mvvm`).

## Interface

- `[ICommandErrorSink.cs:ICommandErrorSink]` — `public interface ICommandErrorSink` exposing `void Report(Exception exception)` and `UserError Describe(Exception exception)`.
- `[CommandErrorSink.cs:CommandErrorSink]` — `public sealed class CommandErrorSink : ICommandErrorSink` exposing `CommandErrorSink(IMessageService messages, ILocalizer localizer)`, `UserError Describe(Exception exception)`, and `void Report(Exception exception)`.
- `[Debouncer.cs:Debouncer]` — `public sealed class Debouncer : IDisposable` exposing `Debouncer(TimeSpan delay, Action<Exception>? onError = null, TimeProvider? timeProvider = null)`, `Task Pending`, `void Cancel()`, `void Debounce(Func<CancellationToken, Task> action)`, and `void Dispose()`.
- `[PageViewModel.cs:PageViewModel]` — `public abstract class PageViewModel : ObservableObject, IDirtyAware, IDisposable` exposing `IsBusy`, `IsDirty`, `DirtyMessageKey`, `PageToken`, `ErrorSink`, `BeginBusy()`, `MarkDirty()`, `MarkClean()`, `ClearDirty()`, `ReportError(...)`, `DescribeError(...)`, `GuardedCommand(...)`, `GuardedSyncCommand(...)`, and `Dispose()`.

## Invariants

- `[CommandErrorSink.cs:CommandErrorSink.NewErrorId]` — Generates an 8-character uppercase hexadecimal error ID when presenting `Known` and `Unexpected` errors via `ErrorPresenter.Present`.
- `[Debouncer.cs:Debouncer]` — Rejects negative `delay` (`ArgumentOutOfRangeException.ThrowIfLessThan`); `Debounce` cancels and disposes any prior `CancellationTokenSource` before scheduling the next delay on `TimeProvider` and throws `ObjectDisposedException` after disposal; cancelled runs are suppressed while non-cancellation exceptions are forwarded to `onError`.
- `[PageViewModel.cs:PageViewModel.BeginBusy]` — Maintains a reentrant `_busyCount`, raising `PropertyChanged` for `IsBusy` only on transitions between 0 and non-zero counts, and guarded async commands always release the busy scope in `finally` (via `using IDisposable busy = BeginBusy()`).
- `[PageViewModel.cs:PageViewModel.GuardedCommand]` — Suppresses `OperationCanceledException` without reporting and forwards any other exception to `ICommandErrorSink.Report(Exception)`; generic `GuardedCommand<T>` disables execution when the command parameter is `null`.
- `[PageViewModel.cs:PageViewModel.Dispose]` — Idempotently cancels and disposes `_pageCts` (`PageToken`).

## Side Effects

- `[CommandErrorSink.cs:CommandErrorSink.Report]` — Classifies and logs the exception via `ErrorPresenter.Present` and displays a toast via `IMessageService.Toast` for non-cancelled errors.
- `[Debouncer.cs:Debouncer.Debounce]` — Allocates and cancels `CancellationTokenSource` instances and schedules delayed async tasks on `TimeProvider`.

## Verification

- Run: `dotnet test dotnet/tests/Pencil2.App.Tests/Pencil2.App.Tests.csproj`
