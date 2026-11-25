# Services

## Overview

Provides application host composition, dependency injection wiring, database lifecycle concurrency gates, single-instance mutex enforcement, Serilog logging configuration, app restart triggers, WPF dialog/toast services, and session state providers (`Pencil2.App.Services`).

## Interface

- `[AppComposition.cs:AppComposition]` — `public static class AppComposition` exposing `AddPencil2Session(this IServiceCollection)` and `AddPencil2Application(this IServiceCollection)` to wire session providers, application services, import pipeline, `DocumentOutputService`, and `UnavailablePort` stubs.
- `[AppHostFactory.cs:Pencil2Options]` — `public sealed record Pencil2Options` defining `DbPath`, encryption, backup retention options, `DataDir`, and `LogPath()`.
- `[AppHostFactory.cs:AppHostFactory]` — `public static class AppHostFactory` exposing `Create(string[]?)`, `ConfigureServices(IServiceCollection, IConfiguration)`, and `AttachGlobalHandlers(...)`.
- `[AppLogging.cs:AppLogging]` — `public static class AppLogging` exposing `ConfigureFileSink(...)`, `ResolveLogPath(...)`, `BootstrapConfiguration(...)`, and `CreateBootstrapLogger(...)`.
- `[AppRestart.cs:IAppRestart]` — `public interface IAppRestart` exposing `void Restart()`.
- `[AppRestart.cs:ProcessAppRestart]` — `public sealed class ProcessAppRestart : IAppRestart`.
- `[AppServices.cs:ILocalizer]` — `public interface ILocalizer` exposing `CurrentCulture`, `GetString`, and `TryGetString`.
- `[AppServices.cs:ResxLocalizer]` — `public sealed class ResxLocalizer : ILocalizer` (defaults `CurrentCulture` to `"ar"`).
- `[AppServices.cs:IShortcutService]` — `public interface IShortcutService` exposing `Register`, `Unregister`, `List`, and `TryHandle`.
- `[AppServices.cs:ShortcutService]` — `public sealed class ShortcutService : IShortcutService`.
- `[CorrectionComposition.cs:CorrectionComposition]` — `public static class CorrectionComposition` exposing `AddCorrectionExecution(this IServiceCollection)`.
- `[CorrectionStoreComposition.cs:CorrectionStoreComposition]` — `public static class CorrectionStoreComposition` exposing `AddCorrectionStores` and per-domain correction store registration helpers.
- `[CsvExportSink.cs:ICsvExportSink]` — `public interface ICsvExportSink` exposing `SaveAsync(string suggestedFileName, string content, CancellationToken)`.
- `[CsvExportSink.cs:SaveFileDialogCsvExportSink]` — `public sealed class SaveFileDialogCsvExportSink : ICsvExportSink`.
- `[DatabaseLifecycle.cs:DatabaseLifecycleState]` — `public enum DatabaseLifecycleState` (`Locked`, `Open`, `BackingUp`, `Restoring`, `Closing`).
- `[DatabaseLifecycle.cs:DatabaseLifecycle]` — `public sealed class DatabaseLifecycle : IDisposable` exposing `State`, `MarkOpen()`, `MarkBackingUp()`, `MarkRestoring()`, `MarkClosing()`, `MarkLocked()`, `EnterSharedAsync`, `EnterExclusiveAsync`, `RunSharedAsync`, and `RunExclusiveAsync`.
- `[GatedBackupService.cs:GatedBackupService]` — `public sealed class GatedBackupService : IBackupService`.
- `[GatedDatabaseKeySlot.cs:GatedDatabaseKeySlot]` — `public sealed class GatedDatabaseKeySlot : IDatabaseKeyPasswordSlot`.
- `[GatedUnitOfWork.cs:GatedUnitOfWork]` — `public sealed class GatedUnitOfWork : IUnitOfWork`.
- `[Messaging.cs:MessageSeverity]` — `public enum MessageSeverity` (`Info`, `Success`, `Warning`, `Error`).
- `[Messaging.cs:ConfirmType]` — `public enum ConfirmType` (`Info`, `Warning`, `Danger`).
- `[Messaging.cs:ConfirmRequest]` — `public sealed record ConfirmRequest(...)`.
- `[Messaging.cs:ConfirmResult]` — `public sealed record ConfirmResult(bool Confirmed, string? Input, bool Dismissed)`.
- `[Messaging.cs:ActionRequest]` — `public sealed record ActionRequest(...)`.
- `[Messaging.cs:ILoadingHandle]` — `public interface ILoadingHandle : IDisposable`.
- `[Messaging.cs:FieldValidation]` — `public sealed record FieldValidation(string Field, string Message, MessageSeverity Severity)`.
- `[Messaging.cs:IMessageService]` — `public interface IMessageService` exposing `Toast`, `Loading`, `ConfirmAsync`, `ActionAsync`, `ReportValidation`, `ToastRaised`, and `ValidationReported`.
- `[Messaging.cs:WpfMessageService]` — `public sealed class WpfMessageService : IMessageService`.
- `[ModuleAvailability.cs:IModuleAvailability]` — `public interface IModuleAvailability` exposing `IsAvailable(Type port)`.
- `[ModuleAvailability.cs:ModuleAvailability]` — `public sealed class ModuleAvailability : IModuleAvailability`.
- `[ReferenceDataComposition.cs:ReferenceDataComposition]` — `public static class ReferenceDataComposition` exposing `AddReferenceDataServices(this IServiceCollection)`.
- `[ReferenceDataComposition.cs:SessionRuleEditAuthorizer]` — `public sealed class SessionRuleEditAuthorizer : IRuleEditAuthorizer`.
- `[Session.cs:AppSession]` — `public sealed class AppSession : IActorProvider, ICycleProvider, ISchoolYearProvider, ISchoolYearActivationHooks, ICorrectionSession, ICorrectionSessionEvents`.
- `[Session.cs:SessionCurrentUser]` — `public sealed class SessionCurrentUser : ICurrentUser`.
- `[Session.cs:RepositoryPageAccessStore]` — `public sealed class RepositoryPageAccessStore : IPageAccessStore`.
- `[Session.cs:WpfUserPrompts]` — `public sealed class WpfUserPrompts : IUserPrompts`.
- `[SingleInstanceService.cs:SingleInstanceService]` — `public sealed class SingleInstanceService : IDisposable` exposing `IsFirstInstance`, `SecondInstanceStarted`, `TryAcquire(...)`, and `Dispose()`.
- `[UnavailablePort.cs:ModuleNotAvailableException]` — `public sealed class ModuleNotAvailableException : UserFacingException`.
- `[UnavailablePort.cs:UnavailablePort]` — `public class UnavailablePort : DispatchProxy` exposing `Create<T>()`.

## Invariants

- `[DatabaseLifecycle.cs:DatabaseLifecycle]` — Enforces asynchronous reader/writer concurrency using a writer-preferring turnstile (`_turnstile`, `_roomEmpty`, `_readersMutex`); `RunSharedAsync` and `RunExclusiveAsync` support per-async-flow re-entrancy via `AsyncLocal` depth counters, while rejecting exclusive entry from a flow holding the shared side and rejecting any entry when `State` is `Locked` or `Closing`.
- `[SingleInstanceService.cs:SingleInstanceService]` — Derives mutex name (`Global\Pencil2_SingleInstance_v2_<hex>`) from SHA256 hash of normalized `options.DataDir`; returns `IsFirstInstance == false` when an existing mutex exists or access is denied.
- `[GatedUnitOfWork.cs:GatedUnitOfWork]` — Executes all unit-of-work queries and commits inside `DatabaseLifecycle.RunSharedAsync`.
- `[GatedBackupService.cs:GatedBackupService]` / `[GatedDatabaseKeySlot.cs:GatedDatabaseKeySlot]` — Runs `CreateBackupAsync`, `RestoreBackupAsync`, and `PromoteStagedPasswordAsync` inside `DatabaseLifecycle.RunExclusiveAsync`.
- `[AppHostFactory.cs:AppHostFactory.ConfigureProviderValidation]` — Enforces `ValidateOnBuild = true` and `ValidateScopes = true` on the DI container.
- `[AppHostFactory.cs:AppHostFactory.AttachGlobalHandlers]` — Marks recoverable UI-thread exceptions (`ExceptionTriage.IsRecoverable`) as toast notifications and treats `ErrorKind.Unexpected` UI exceptions as fatal (modal dialog + `app.Shutdown(1)`).
- `[AppRestart.cs:ProcessAppRestart.Restart]` — Invokes `BeforeLaunch` to release the single-instance mutex before shutting down `Application.Current` and spawning a new process.
- `[UnavailablePort.cs:UnavailablePort.Invoke]` — Fails closed by returning faulted `Task`/`Task<T>` or throwing `ModuleNotAvailableException` (`Code == "MODULE_NOT_AVAILABLE"`).

## Side Effects

- `[SingleInstanceService.cs:SingleInstanceService]` — Allocates, releases, and disposes a system-level OS named `Mutex`.
- `[AppLogging.cs:AppLogging]` — Creates log directories and configures Serilog daily rolling log files (`retainedFileCountLimit: 14`).
- `[AppHostFactory.cs:AppHostFactory.Create]` — Initializes SQLCipher native provider (`SqliteConnectionFactory.EnsureInitialized()`), creates `options.DataDir`, and configures Serilog.
- `[AppComposition.cs:AppComposition.AddPencil2Session]` — Wires `AppSession.ContextChanged` to `ImportStageStore.InvalidatePending()`.
- `[AppRestart.cs:ProcessAppRestart.Restart]` — Calls `Application.Current.Shutdown()` and launches a new OS process via `Process.Start`.
- `[GatedBackupService.cs:GatedBackupService.RestoreBackupAsync]` — Transitions `DatabaseLifecycle` to `Closing` and invokes `IAppRestart.Restart()` after restore completes.
- `[CsvExportSink.cs:SaveFileDialogCsvExportSink.SaveAsync]` — Displays `SaveFileDialog` and writes UTF-8 (without extra BOM) CSV files to the user-selected filesystem path.
- `[Messaging.cs:WpfMessageService]` — Marshals toast/dialog work onto the WPF UI dispatcher, shows `DialogWindow` modals, and invokes `ToastRaised`/`ValidationReported` events.

## Verification

- Run: `dotnet test dotnet/tests/Pencil2.App.Tests/Pencil2.App.Tests.csproj`
