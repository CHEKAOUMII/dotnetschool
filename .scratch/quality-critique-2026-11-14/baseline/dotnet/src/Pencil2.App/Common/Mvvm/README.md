# Common.Mvvm

## Overview

Provides MVVM building blocks including page view-model base abstractions, busy-state tracking, debouncing, and command error aggregation sinks (`Pencil2.App.Common.Mvvm`).

## Interface

- `[ICommandErrorSink.cs:ICommandErrorSink]` — `public interface ICommandErrorSink` exposing `void Report(Exception exception)`.
- `[CommandErrorSink.cs:CommandErrorSink]` — `public sealed class CommandErrorSink : ICommandErrorSink` exposing `IObservable<Exception> Errors`.
- `[Debouncer.cs:Debouncer]` — `public sealed class Debouncer : IDisposable` exposing `Debouncer(TimeSpan delay, Action action, IScheduler? scheduler = null)`, `Trigger()`, and `Dispose()`.
- `[PageViewModel.cs:PageViewModel]` — `public abstract class PageViewModel : ObservableObject, IDisposable` exposing `bool IsBusy`, `IDisposable EnterBusyScope()`, command factories (`CreateAsyncCommand`, `CreateCommand`), and `CancellationToken DisposedToken`.

## Invariants

- `[PageViewModel.cs:PageViewModel.EnterBusyScope]` — Maintains an internal reentrant `_busyCount`, notifying `PropertyChanged` for `IsBusy` only on transitions between 0 and non-zero counts.
- `[PageViewModel.cs:PageViewModel.CreateAsyncCommand]` — Catches and suppresses `OperationCanceledException` without error reporting, routing any other unhandled exception to `ICommandErrorSink.Report(Exception)`.
- `[PageViewModel.cs:PageViewModel.Dispose]` — Cancels and disposes `_cts`, signalling `DisposedToken` and preventing subsequent busy state transitions.
- `[Debouncer.cs:Debouncer.Trigger]` — Disposes any pending timer subscription before scheduling a new delayed execution on the given or default thread pool scheduler.

## Side Effects

- `[CommandErrorSink.cs:CommandErrorSink.Report]` — Pushes exceptions to an Rx `Subject<Exception>` stream.
- `[Debouncer.cs:Debouncer.Trigger]` — Allocates and disposes timer subscriptions on the Rx scheduler.

## Verification

- Run: `dotnet test dotnet/tests/Pencil2.App.Tests/Pencil2.App.Tests.csproj`
