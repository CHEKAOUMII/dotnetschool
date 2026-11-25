# Common.Session

## Overview

Defines session-level service contracts and hand-off slots for cross-module destination switching, cycle selection, active school-year coordination, and activation lifecycle hooks (`Pencil2.App.Common.Session`).

## Interface

- `[SessionContracts.cs:IDestinationSwitcher]` — `public interface IDestinationSwitcher` exposing `Task<bool> SwitchAsync(string? schoolYear, string? cycleCode, CancellationToken ct = default)`.
- `[SessionContracts.cs:ICycleProvider]` — `public interface ICycleProvider` exposing `ListAsync`, `GetActiveAsync`, and `SetActiveAsync`.
- `[SessionContracts.cs:ISchoolYearProvider]` — `public interface ISchoolYearProvider : Application.Staff.ISchoolYearProvider` exposing `ListAsync`, `GetActiveAsync`, `SetActiveAsync`, and `event Action<string>? ActiveYearChanged`.
- `[SessionContracts.cs:ISchoolYearActivationHooks]` — `public interface ISchoolYearActivationHooks` exposing `void AddActivationHandler(Func<string, CancellationToken, Task> handler)`.
- `[ImportResumeSlot.cs:ImportResumeSlot]` — `public sealed class ImportResumeSlot` exposing `Put(ImportKind kind, IReadOnlyList<string> paths)`, `Take(TimeSpan maxAge)`, and `Clear()`.

## Invariants

- `[ImportResumeSlot.cs:ImportResumeSlot.Put]` — Requires non-null `paths` (`ArgumentNullException.ThrowIfNull`); snapshots paths array and overwrites any existing pending entry thread-safely under lock.
- `[ImportResumeSlot.cs:ImportResumeSlot.Take]` — Atomically takes and clears the pending entry; returns `null` if empty or if `clock.GetUtcNow() - entry.CreatedAt > maxAge`.
- `[ImportResumeSlot.cs:ImportResumeSlot.Clear]` — Resets the stored entry to `null` under lock.

## Side Effects

- None

## Verification

- Run: `dotnet test dotnet/tests/Pencil2.App.Tests/Pencil2.App.Tests.csproj`
