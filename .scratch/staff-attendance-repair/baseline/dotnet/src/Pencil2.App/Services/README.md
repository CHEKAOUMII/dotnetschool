# Services

## Overview

Provides application host composition, dependency injection wiring, database lifecycle concurrency gates, single-instance mutex enforcement, Serilog logging configuration, app restart triggers, WPF dialog/toast services, and session state providers (`Pencil2.App.Services`).

## Interface

- `[AppComposition.cs:AppComposition]` — `public static class AppComposition` configuring service collections, navigation mappings, and view-model dependencies.
- `[AppHostFactory.cs:Pencil2Options]` — `public sealed record Pencil2Options` defining paths for application data directory, database file, log directory, and backups.
- `[AppHostFactory.cs:AppHostFactory]` — `public static class AppHostFactory` building Microsoft.Extensions.Hosting `IHost`.
- `[AppLogging.cs:AppLogging]` — `public static class AppLogging` configuring Serilog rolling file sinks and console sinks.
- `[AppRestart.cs:IAppRestart]` — `public interface IAppRestart` exposing `void Restart()`.
- `[AppRestart.cs:ProcessAppRestart]` — `public sealed class ProcessAppRestart : IAppRestart`.
- `[AppServices.cs:ILocalizer]` — `public interface ILocalizer` exposing `GetString` and culture resolution.
- `[AppServices.cs:ResxLocalizer]` — `public sealed class ResxLocalizer : ILocalizer`.
- `[AppServices.cs:IShortcutService]` — `public interface IShortcutService`.
- `[AppServices.cs:ShortcutService]` — `public sealed class ShortcutService : IShortcutService`.
- `[CorrectionComposition.cs:CorrectionComposition]` — `public static class CorrectionComposition`.
- `[CorrectionStoreComposition.cs:CorrectionStoreComposition]` — `public static class CorrectionStoreComposition`.
- `[CsvExportSink.cs:ICsvExportSink]` — `public interface ICsvExportSink` exposing `ExportAsync`.
- `[CsvExportSink.cs:SaveFileDialogCsvExportSink]` — `public sealed class SaveFileDialogCsvExportSink : ICsvExportSink`.
- `[DatabaseLifecycle.cs:DatabaseLifecycleState]` — `public enum DatabaseLifecycleState` (`Locked`, `Open`, `BackingUp`, `Restoring`, `Closing`).
- `[DatabaseLifecycle.cs:DatabaseLifecycle]` — `public sealed class DatabaseLifecycle : IDisposable` exposing `State`, `RunSharedAsync`, `RunExclusiveAsync`, and state transition events.
- `[GatedBackupService.cs:GatedBackupService]` — `public sealed class GatedBackupService : IBackupService`.
- `[GatedDatabaseKeySlot.cs:GatedDatabaseKeySlot]` — `public sealed class GatedDatabaseKeySlot`.
- `[GatedUnitOfWork.cs:GatedUnitOfWork]` — `public sealed class GatedUnitOfWork : IUnitOfWork`.
- `[Messaging.cs:MessageSeverity]` — `public enum MessageSeverity` (`Info`, `Success`, `Warning`, `Error`).
- `[Messaging.cs:ConfirmType]` — `public enum ConfirmType` (`Question`, `Warning`, `Danger`).
- `[Messaging.cs:ConfirmRequest]` — `public sealed record ConfirmRequest(...)`.
- `[Messaging.cs:ConfirmResult]` — `public sealed record ConfirmResult(bool Confirmed, string? Input, bool Dismissed)`.
- `[Messaging.cs:IMessageService]` — `public interface IMessageService`.
- `[Messaging.cs:WpfMessageService]` — `public sealed class WpfMessageService : IMessageService`.
- `[ModuleAvailability.cs:IModuleAvailability]` — `public interface IModuleAvailability`.
- `[ModuleAvailability.cs:ModuleAvailability]` — `public sealed class ModuleAvailability : IModuleAvailability`.
- `[ReferenceDataComposition.cs:ReferenceDataComposition]` — `public static class ReferenceDataComposition`.
- `[ReferenceDataComposition.cs:SessionRuleEditAuthorizer]` — `public sealed class SessionRuleEditAuthorizer : IRuleEditAuthorizer`.
- `[Session.cs:AppSession]` — `public sealed class AppSession : IActorProvider, ICycleProvider, ISchoolYearProvider, ISchoolYearActivationHooks, ICorrectionSession, ICorrectionSessionEvents`.
- `[Session.cs:SessionCurrentUser]` — `public sealed class SessionCurrentUser : ICurrentUser`.
- `[Session.cs:RepositoryPageAccessStore]` — `public sealed class RepositoryPageAccessStore : IPageAccessStore`.
- `[Session.cs:WpfUserPrompts]` — `public sealed class WpfUserPrompts : IUserPrompts`.
- `[SingleInstanceService.cs:SingleInstanceService]` — `public sealed class SingleInstanceService : IDisposable` exposing `IsFirstInstance`.
- `[UnavailablePort.cs:ModuleNotAvailableException]` — `public sealed class ModuleNotAvailableException : UserFacingException`.
- `[UnavailablePort.cs:UnavailablePort]` — `public class UnavailablePort : DispatchProxy`.

## Invariants

- `[DatabaseLifecycle.cs:DatabaseLifecycle]` — Enforces asynchronous reader/writer concurrency using a writer-preferring turnstile; allows concurrent shared execution while serializing exclusive operations (`BackingUp`, `Restoring`).
- `[SingleInstanceService.cs:SingleInstanceService]` — Derives mutex name from SHA256 hash of data directory path; returns `IsFirstInstance == false` when an existing mutex cannot be acquired.
- `[GatedUnitOfWork.cs:GatedUnitOfWork]` — Executes all unit-of-work queries and commits inside `DatabaseLifecycle.RunSharedAsync`.
- `[AppRestart.cs:ProcessAppRestart.Restart]` — Invokes pre-launch hook to release single-instance mutex before spawning new process.

## Side Effects

- `[SingleInstanceService.cs:SingleInstanceService]` — Allocates and disposes system-level OS named Mutex.
- `[AppLogging.cs:AppLogging]` — Configures Serilog and opens rolling log files on the local filesystem.
- `[AppRestart.cs:ProcessAppRestart.Restart]` — Launches a new OS process via `Process.Start` and terminates current application.
- `[CsvExportSink.cs:SaveFileDialogCsvExportSink.ExportAsync]` — Writes CSV files to the user-selected filesystem path.

## Verification

- Run: `dotnet test dotnet/tests/Pencil2.App.Tests/Pencil2.App.Tests.csproj`
