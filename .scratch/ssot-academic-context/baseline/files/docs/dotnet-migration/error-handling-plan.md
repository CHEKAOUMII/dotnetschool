# Pencil2 .NET — Error and Message Handling Plan

Status: COMPLETED (2026-10-24). Follow-up to `hardening-plan.md` Task 14 (`GuardedCommand`,
`ICommandErrorSink`, `ExceptionTriage`). Breaking changes are allowed (nothing is deployed).

Paths are relative to `dotnet/` unless they start with `docs/`. Before starting, read `hardening-plan.md` Task 14
and decisions D-HP11 to D-HP15 in `docs/dotnet-migration/decisions.md`.

## Problem statement (verified in code on 2026-10-23)
Global handlers, Serilog file logging, `IMessageService` and guarded async commands already exist. The policy for
what the user sees, and what gets logged, is what's broken:

1. Raw exception text reaches the user. `CommandErrorSink.Report` (`src/Pencil2.App/Common/Mvvm/CommandErrorSink.cs`)
   toasts `exception.Message` at Error severity for every exception type, so a `NullReferenceException` or an English
   SQLite message looks the same as a validation message. No reference ID links the toast to the log.
   `AppHostFactory.UnhandledMessage` (comment M12) appends `exception.Message` on the dispatcher path too.
2. 26 local `catch (Exception ex)` blocks bypass the sink. They toast `ex.Message` through `IUserPrompts` and log
   nothing. Another 13 put `ex.Message` into an inline status property, also without logging (inventory in Task 8).
3. Four catch blocks show friendly copy and log nothing, so those failures are silent (Dashboard, Teachers list,
   Students list load and card). `LoginViewModel` logs, but shows a hard-coded Arabic string.
4. "Expected" is a hand-maintained list of five types in `ExceptionTriage` (`src/Pencil2.App/Common/ExceptionTriage.cs`)
   with no common base class. Several user-facing Arabic messages are thrown as `ArgumentException` or
   `InvalidOperationException`, so they can't be told apart from bugs.
5. Database and file errors are never translated. A `SqliteException` (busy, locked, UNIQUE/FK constraint) or an
   `IOException` (export file open in Excel) reaches the user as raw English text.
6. Startup failures before the host is built leave no log. The cipher check, the single-instance check and
   `AppHostFactory.Create` run before Serilog is configured, and there is no bootstrap logger, so
   `Log.Fatal("Startup failed")` goes to Serilog's silent default logger. The startup `MessageBox` hard-codes Arabic
   and appends `ex.Message`.
7. Toasts raised before the shell exists are dropped. `ShellViewModel` is the only `ToastRaised` subscriber.
   `SetupViewModel` reports its errors as toasts, so first-run setup errors are invisible.
8. Sync `RelayCommand`s bypass the guard. 17 sites construct toolkit `RelayCommand`s directly. An exception there
   reaches `DispatcherUnhandledException`, is classed as fatal, and closes the app. That path includes ImportCenter
   `ExportReport` (file I/O), `CopyReport` (clipboard) and Shell `ToggleTheme` (writes `settings.json`).
9. The `AppDomain.UnhandledException` handler logs but never flushes before the process dies.

## Requirements
- E1: One error policy decides kind, log entry and user text for every failure that reaches the UI. The command
  sink, local catch blocks, the dispatcher handler and the startup catch all use it.
- E2: Expected failures derive from `UserFacingException`. The user sees their message as-is, as a Warning toast.
  They are logged at Information level without a stack trace.
- E3: Known infrastructure failures (database busy/locked/read-only/full/damaged, constraint violations, concurrency,
  file in use, access denied, disk full) show specific localized text plus a reference ID. They are logged at Error
  level with the stack trace and the ID.
- E4: Everything else is unexpected. The user sees `ErrorUnexpected` plus a reference ID and never the exception text.
  It is logged at Error level with the stack trace and the ID.
- E5: Every failure shown to the user is logged exactly once.
- E6: Startup is logged from the first line of `OnStartup`, into the same log folder the host uses.
- E7: No Warning or Error message is lost before the shell exists.
- E8: Every command is guarded, sync commands included. Source-scan tests stop direct toolkit command construction and
  `ex.Message` in the App.
- E9: Every new user-facing string goes into both `Strings.resx` and `Strings.fr.resx` (`LocalizationParityTests`
  enforces key parity).
- Every task ends with `pwsh dotnet/build.ps1` green (Release, `-warnaserror`, all tests). Record each behavior change
  as a D-EH* decision in `docs/dotnet-migration/decisions.md`, and keep `status.md` accurate.

## Design

### Error kinds
| Kind | How it's recognized | Log | User sees | Toast severity | Dispatcher |
|---|---|---|---|---|---|
| Cancelled | `OperationCanceledException` (after unwrapping) | nothing | nothing | none | recoverable |
| Expected | `UserFacingException` subclass | Information, no stack: type, `Code`, message | `ex.Message` | Warning | recoverable |
| Known | a DB/file failure found anywhere in the inner-exception chain | Error with stack, `{ErrorId}`, `{MessageKey}` | localized text + reference | Error | recoverable |
| Unexpected | anything else | Error with stack, `{ErrorId}` | `ErrorUnexpected` + reference | Error | fatal: dialog + `Shutdown(1)` |

Unwrapping happens before classification:
- An `AggregateException` is flattened. If every inner exception is a cancellation, the result is Cancelled.
  Otherwise the first non-cancellation inner exception is classified.
- A `TargetInvocationException` with an inner exception is replaced by that inner exception.
- Repeat until neither rule applies.

The reference ID is the first 8 hex characters of a GUID, uppercase (for example `A1B2C3D4`). It appears in the
rendered log message, so support can search the log file for it.

```mermaid
flowchart TD
  A[Exception reaches a command guard, a local catch, the dispatcher or the startup catch] --> B[ErrorClassifier.Classify]
  B -->|Cancelled| C[No log, no message]
  B -->|Expected| D[Log Information without stack<br/>Warning toast: ex.Message]
  B -->|Known| E[Log Error + ErrorId<br/>Error toast: localized text + reference]
  B -->|Unexpected| F[Log Error + ErrorId<br/>Error toast: ErrorUnexpected + reference]
  F -->|dispatcher path only| G[Fatal dialog + Shutdown 1]
```

### Types
Domain, in the new file `src/Pencil2.Domain/Common/UserFacingException.cs`:
```csharp
namespace Pencil2.Domain.Common;

/// <summary>
/// Expected failure whose Message is written for the user and is safe to show as-is.
/// Anything else that reaches the UI is unexpected: logged with a reference id and shown generically.
/// </summary>
public abstract class UserFacingException : Exception
{
    protected UserFacingException(string message) : base(message) { }

    protected UserFacingException(string message, Exception? innerException) : base(message, innerException) { }

    /// <summary>Stable machine code for logs and tests; null when the failure has none.</summary>
    public virtual string? Code => null;
}

/// <summary>Business-rule refusal when no more specific user-facing type fits.</summary>
public sealed class BusinessRuleException : UserFacingException
{
    private readonly string? _code;

    public BusinessRuleException(string message, string? code = null, Exception? innerException = null)
        : base(message, innerException) => _code = code;

    public override string? Code => _code;
}
```

Infrastructure, in the new file `src/Pencil2.Infrastructure/Data/DbFailureClassifier.cs`. It classifies one exception
and does not walk the chain. It uses the `SQLitePCL.raw` constants, not magic numbers:
```csharp
public enum DbFailure { None, Busy, ReadOnly, DiskFull, Damaged, Duplicate, RelatedRecord, InvalidData, ConcurrentChange }

public static class DbFailureClassifier
{
    public static DbFailure Classify(Exception exception) => exception switch
    {
        DbUpdateConcurrencyException => DbFailure.ConcurrentChange,
        SqliteException { SqliteErrorCode: raw.SQLITE_BUSY or raw.SQLITE_LOCKED } => DbFailure.Busy,
        SqliteException { SqliteErrorCode: raw.SQLITE_READONLY } => DbFailure.ReadOnly,
        SqliteException { SqliteErrorCode: raw.SQLITE_FULL } => DbFailure.DiskFull,
        SqliteException { SqliteErrorCode: raw.SQLITE_CORRUPT or raw.SQLITE_NOTADB } => DbFailure.Damaged,
        SqliteException { SqliteErrorCode: raw.SQLITE_CONSTRAINT, SqliteExtendedErrorCode:
            raw.SQLITE_CONSTRAINT_UNIQUE or raw.SQLITE_CONSTRAINT_PRIMARYKEY } => DbFailure.Duplicate,
        SqliteException { SqliteErrorCode: raw.SQLITE_CONSTRAINT, SqliteExtendedErrorCode:
            raw.SQLITE_CONSTRAINT_FOREIGNKEY } => DbFailure.RelatedRecord,
        SqliteException { SqliteErrorCode: raw.SQLITE_CONSTRAINT } => DbFailure.InvalidData,
        _ => DbFailure.None,
    };
}
```

App, in the new folder `src/Pencil2.App/Common/Errors/` (namespace `Pencil2.App.Common.Errors`):
- `ErrorClassifier.cs` holds:
  - `enum ErrorKind { Cancelled, Expected, Known, Unexpected }`
  - `sealed record ErrorClassification(ErrorKind Kind, Exception Root, string? MessageKey)`
  - `static ErrorClassification ErrorClassifier.Classify(Exception)`, which is pure: no logging, no localization.
  
  The Known check walks `root`, `root.InnerException` and so on. It calls `DbFailureClassifier.Classify` and maps
  the result to a key, then checks:
  - `UnauthorizedAccessException` → `Error.FileAccessDenied`
  - `IOException` with `(HResult & 0xFFFF)` 32 or 33 → `Error.FileInUse` (sharing or lock violation)
  - `IOException` with `(HResult & 0xFFFF)` 39 or 112 → `Error.DiskFull`

  The `UserFacingException` check runs before the Known walk. A `BusinessRuleException` that wraps a
  `SqliteException` is therefore Expected.
- `KnownFailureKeys.cs` holds the resx key constants listed in the next section.
- `UserError.cs` holds
  `sealed record UserError(ErrorKind Kind, string Message, MessageSeverity Severity, string? ErrorId, string ReferenceSuffix)`.
  - `ReferenceSuffix` is `" " + localizer.GetString("Error.Reference", id)` when `ErrorId` is set, and empty
    otherwise.
  - For Cancelled the result is `Message = ""`, `Severity = Info`, no ID.
  - For Expected with a blank message, use `ErrorUnexpected` (no ID).
- `ErrorPresenter.cs` holds an internal static
  `UserError Present(Exception, ILocalizer, Serilog.ILogger, Func<string> newErrorId)`. It classifies, writes the log
  entry from the kinds table and builds the `UserError`. For Known and Unexpected it logs the original exception, not
  the unwrapped root, so the whole chain is kept.
  - Expected: `logger.Information("User-facing failure {ExceptionType} {ErrorCode}: {UserMessage}", ...)`, with no
    exception object attached.
  - Known: `logger.Error(exception, "Known failure {ErrorId} {MessageKey}", id, key)`.
  - Unexpected: `logger.Error(exception, "Unexpected failure {ErrorId}", id)`.

Changed contracts:
```csharp
// src/Pencil2.App/Common/Mvvm/ICommandErrorSink.cs. The name is kept to avoid churn; it now serves all UI failures.
public interface ICommandErrorSink
{
    /// <summary>Classifies, logs and toasts a failure. Cancellation is ignored.</summary>
    void Report(Exception exception);

    /// <summary>Classifies and logs a failure without a toast, for pages that show errors inline.</summary>
    UserError Describe(Exception exception);
}
```
`CommandErrorSink` gets a public constructor `(IMessageService messages, ILocalizer localizer)`, which DI uses. It
also gets an internal constructor that adds `Func<string> newErrorId` and `Serilog.ILogger? logger`, for tests
(`InternalsVisibleTo Pencil2.App.Tests` already exists). Production resolves `Log.Logger` at call time, not at
construction. `Describe` calls `ErrorPresenter.Present`. `Report` calls `Describe` and toasts unless the kind is
Cancelled. Expose `internal static string NewErrorId()`.

`PageViewModel` gets these helpers:
```csharp
protected void ReportError(Exception exception) => _errorSink.Report(exception);
protected UserError DescribeError(Exception exception) => _errorSink.Describe(exception);
protected IRelayCommand GuardedSyncCommand(Action execute, Func<bool>? canExecute = null);
protected IRelayCommand<T> GuardedSyncCommand<T>(Action<T?> execute, Predicate<T?>? canExecute = null);
```
The sync guard is try/catch: `OperationCanceledException` is ignored, anything else goes to `_errorSink.Report`. It
takes no busy scope.

### Resource strings (add to both resx files)
| Key | Arabic (`Strings.resx`) | French (`Strings.fr.resx`) |
|---|---|---|
| `Error.Reference` | `(رقم المرجع: {0})` | `(Référence : {0})` |
| `Error.Fatal` | `حدث خطأ غير متوقع وسيتم إغلاق البرنامج. تم تسجيل التفاصيل في ملف السجل.` | `Une erreur inattendue est survenue et l’application va se fermer. Les détails ont été journalisés.` |
| `Error.StartupFailed` | `تعذر تشغيل البرنامج.` | `Impossible de démarrer l’application.` |
| `Error.DatabaseBusy` | `قاعدة البيانات مشغولة حاليا. أعد المحاولة بعد لحظات.` | `La base de données est occupée. Réessayez dans quelques instants.` |
| `Error.DatabaseReadOnly` | `تعذر الحفظ لأن ملف قاعدة البيانات للقراءة فقط أو لا تملك صلاحية الكتابة عليه.` | `Enregistrement impossible : la base est en lecture seule ou l’écriture est refusée.` |
| `Error.DatabaseDamaged` | `تعذر قراءة قاعدة البيانات: الملف تالف أو مفتاح التشفير غير صحيح.` | `Lecture de la base impossible : fichier endommagé ou clé de chiffrement incorrecte.` |
| `Error.DiskFull` | `لا توجد مساحة كافية على القرص.` | `Espace disque insuffisant.` |
| `Error.DuplicateRecord` | `يوجد سجل بنفس المعطيات مسبقا.` | `Un enregistrement identique existe déjà.` |
| `Error.RelatedRecordConflict` | `تعذرت العملية لأن السجل مرتبط بمعطيات أخرى.` | `Opération impossible : l’enregistrement est lié à d’autres données.` |
| `Error.InvalidData` | `بعض المعطيات ناقصة أو غير صالحة.` | `Certaines données sont manquantes ou invalides.` |
| `Error.ConcurrentChange` | `تم تعديل هذا السجل أو حذفه في هذه الأثناء. أعد تحميل الصفحة ثم حاول مجددا.` | `Cet enregistrement a été modifié ou supprimé entre-temps. Rechargez la page puis réessayez.` |
| `Error.FileInUse` | `الملف مفتوح في برنامج آخر. أغلقه ثم أعد المحاولة.` | `Le fichier est ouvert dans un autre programme. Fermez-le puis réessayez.` |
| `Error.FileAccessDenied` | `لا تملك صلاحية الوصول إلى هذا الملف أو المجلد.` | `Accès refusé à ce fichier ou dossier.` |
| `Dialog.ErrorTitle` | `خطأ` | `Erreur` |
| `Dialog.WarningTitle` | `تنبيه` | `Avertissement` |

Keep the existing `ErrorUnexpected` text. The OK button of the fallback dialog reuses `DialogConfirmInfo`.

## Task breakdown
Each task is test-first: write the failing tests, implement, then run `pwsh dotnet/build.ps1` until it is green.
Tasks are sequential. Tasks 5 to 8 depend on Task 4.

### Task 1: Record a green baseline
- Objective: run `pwsh dotnet/build.ps1` and record the passed and skipped test counts in `status.md` under a new
  heading "Error-handling pass (D-EH*)".
- Add `## Error-handling pass decisions (D-EH*)` to `decisions.md`, after the D-HP section.
- If the baseline fails, stop and report. Don't fix unrelated breakage silently.

### Task 2: `UserFacingException` and reclassifying the throw sites
- Objective: add `UserFacingException` and `BusinessRuleException`, and make the existing expected failures derive
  from the base.
- Rebase these types:
  - `StudentValidationException` (`src/Pencil2.Domain/Students/Student.cs`): `public override string? Code { get; }`.
  - `AuthorizationException` (`src/Pencil2.Application/Auth/AccessPolicy.cs`) and
    `CycleAccess.CycleAccessException` (`src/Pencil2.Application/Auth/CycleAccess.cs`):
    `public override string Code { get; }`. A non-null override of the nullable base is allowed, so existing
    `error.Code` call sites and tests stay unchanged.
  - `AbsenceValidationException` (`src/Pencil2.Application/Absences/AbsenceService.cs`):
    `public override string? Code { get; }`.
  - `ModuleNotAvailableException` (`src/Pencil2.App/Services/UnavailablePort.cs`): change its base from
    `InvalidOperationException` to `UserFacingException`, with `Code => "MODULE_NOT_AVAILABLE"`. This is verified
    safe: the only `catch (InvalidOperationException)` sites in src are the dialog `ShowDialog` guards in
    `Messaging.cs`, which are unrelated.
- Change these throw sites, whose messages are written for users, to user-facing types:
  - `src/Pencil2.App/Startup/StartupCoordinator.cs`, `FirstRunSetup.CreateInitialAdminAsync`:
    - the two `ArgumentException`s (admin name, password length) → `BusinessRuleException`
    - `InvalidOperationException("الإعداد الأولي تم مسبقا")` → `BusinessRuleException(..., "SETUP_ALREADY_DONE")`
  - `StartupCoordinator.EnsurePreMigrationBackupAsync`: the wrapping `InvalidOperationException` →
    `BusinessRuleException(message, "PRE_MIGRATION_BACKUP_FAILED", ex)`.
  - `src/Pencil2.App/Dashboard/DashboardViewModel.cs:139` → `BusinessRuleException`.
  - `src/Pencil2.Application/Absences/AbsenceService.cs:370` calls `AbsenceMonth.Validate`, which throws
    `ArgumentException`. Users currently see that message with " (Parameter 'value')" appended.
    - Add `public static bool IsValid(string? value)` to `src/Pencil2.Domain/Absences/AbsenceMonth.cs`, sharing the
      parse logic.
    - In the service, throw `AbsenceValidationException("month: صيغة الشهر غير صحيحة (رقم 1-12 أو YYYY-MM أو «سنوي»)", "INVALID_MONTH")`.
    - Keep `Validate` as it is: `ValueNormalizationTests` pins its `ArgumentException`.
- Leave these as unexpected. They are internal invariants, or handled locally:
  - `InvalidOperationException("قاعدة البيانات غير مفتوحة")` in `FirstRunSetup.GenerateRecoveryKeyAsync` and
    `DatabaseKeySlotPasswordSync`
  - `KeyUnlockException`, which the unlock loop handles (see Out of scope)
  - `ReferenceDataException`
- Re-run this inventory before you finish, and decide each new hit the same way:
  `rg -n "throw new (ArgumentException|InvalidOperationException|NotSupportedException)\(" src/Pencil2.Application src/Pencil2.Domain src/Pencil2.App`.
  Only user-input or business-rule refusals become user-facing. Programming errors stay as they are.
- Tests:
  - Each rebased type `is UserFacingException` and keeps its `Code`.
  - A `BusinessRuleException` exposes its code and inner exception.
  - Update tests that asserted the old types at the changed throw sites (search `Throws<ArgumentException>` and
    `Throws<InvalidOperationException>` around `CreateInitialAdminAsync` and `MigrateAsync`).
  - An absence row with month `"2024-13"` throws `AbsenceValidationException` with code `INVALID_MONTH`.
- Decision D-EH1: user-facing failures are the `UserFacingException` hierarchy. List the reclassified sites.

### Task 3: `ErrorClassifier`, `DbFailureClassifier` and triage
- Objective: add the pure classifier (App), the DB classifier (Infrastructure) and `KnownFailureKeys`. Rewrite
  `ExceptionTriage.IsRecoverable` as `ErrorClassifier.Classify(exception).Kind is not ErrorKind.Unexpected`, keeping
  the `ArgumentNullException` check.
- Guidance:
  - App walks the exception chain. Infrastructure classifies one exception and knows nothing about resx.
  - Map `DbFailure` to keys in App: Busy → `Error.DatabaseBusy`, ReadOnly → `Error.DatabaseReadOnly`, DiskFull →
    `Error.DiskFull`, Damaged → `Error.DatabaseDamaged`, Duplicate → `Error.DuplicateRecord`, RelatedRecord →
    `Error.RelatedRecordConflict`, InvalidData → `Error.InvalidData`, ConcurrentChange → `Error.ConcurrentChange`.
  - If `SqliteExtendedErrorCode` turns out to be unpopulated in the real-database tests, fall back to the message
    prefixes `"UNIQUE constraint failed"` and `"FOREIGN KEY constraint failed"`, and record that in D-EH2.
  - If a constant is missing from `SQLitePCL.raw` in SQLitePCLRaw 2.1.11, declare a private `const int` with the
    documented SQLite value: UNIQUE 2067, PRIMARYKEY 1555, FOREIGNKEY 787.
- Tests in `tests/Pencil2.Infrastructure.Tests/Data/DbFailureClassifierTests.cs`, against a real SQLite connection
  (temp file or in-memory; follow the existing tests' provider setup):
  - `UNIQUE` violation → Duplicate.
  - `PRAGMA foreign_keys=ON` FK violation → RelatedRecord.
  - `NOT NULL` violation → InvalidData.
  - Constructed `new SqliteException("database is locked", raw.SQLITE_BUSY)` → Busy, and the same for READONLY,
    FULL and NOTADB.
  - `new DbUpdateConcurrencyException(...)` → ConcurrentChange.
  - `InvalidOperationException` → None.
- Tests in `tests/Pencil2.App.Tests/Common/ErrorClassifierTests.cs`:
  - Cancelled: `OperationCanceledException`, `TaskCanceledException`, `AggregateException` of cancellations.
  - Expected: every `UserFacingException` subtype, `TargetInvocationException(new StudentValidationException(..))`,
    `AggregateException(new AuthorizationException(..))`, and a `BusinessRuleException` wrapping a `SqliteException`.
  - Known: `DbUpdateException("x", sqliteUnique)` → `Error.DuplicateRecord`; an `InvalidOperationException` wrapping
    a busy `SqliteException` → `Error.DatabaseBusy`;
    `new IOException("in use", unchecked((int)0x80070020))` → `Error.FileInUse`; `UnauthorizedAccessException` →
    `Error.FileAccessDenied`.
  - Unexpected: `InvalidOperationException`, `NullReferenceException`, `ArgumentException`, `KeyUnlockException`,
    `ReferenceDataException`, and an `AggregateException` with a non-cancellation inner exception.
- Update `ExceptionTriageTests`: add `BusinessRuleException` and the Known samples to the recoverable list. The fatal
  list keeps its entries and gains `KeyUnlockException`.
- Decision D-EH2: the Known failure map. The dispatcher now treats Known failures as recoverable.

### Task 4: One policy in `CommandErrorSink`, and the `PageViewModel` helpers
- Objective:
  - Add `UserError`, `ErrorPresenter` and the resx keys.
  - Extend `ICommandErrorSink` with `Describe` and rewrite `CommandErrorSink` as specified in Design.
  - Add `ReportError`/`DescribeError` to `PageViewModel` (`GuardedSyncCommand` comes in Task 7).
- Guidance:
  - DI registration stays `AddSingleton<ICommandErrorSink, CommandErrorSink>()` in `AppHostFactory.ConfigureServices`.
    `CompositionTests` still asserts the concrete type.
  - Update the constructor calls `new CommandErrorSink(messages)` → `new CommandErrorSink(messages, localizer)` in
    `SidebarTests` (two places), `ShellViewModelTests` and `ShutdownCoordinatorTests`.
  - About 20 test fakes implement `ICommandErrorSink`; find them with `rg ": ICommandErrorSink" tests`. Replace them
    with one shared `tests/Pencil2.App.Tests/TestDoubles/RecordingErrorSink.cs`:
    - It exposes `Reported` and `Described` lists.
    - `Describe` returns `new UserError(ErrorKind.Unexpected, exception.Message, MessageSeverity.Error, null, string.Empty)`,
      so existing inline-status assertions keep passing.
    - Keep per-file fakes only where a test needs different behavior.
  - For log assertions, build a Serilog logger over a small test `ILogEventSink` that collects events
    (`new LoggerConfiguration().WriteTo.Sink(sink).CreateLogger()`). Don't add packages, and never replace the global
    `Log.Logger` in tests.
- Tests in `tests/Pencil2.App.Tests/Common/CommandErrorSinkTests.cs`. Use the real `WpfMessageService`
  (subscribe to `ToastRaised`), the real `ResxLocalizer`, the fixed ID `"TESTID01"` and the collecting logger:
  - `StudentValidationException("رمز التلميذ مطلوب")`: toast is exactly that text, at Warning. One Information event,
    no exception attached, null `ErrorId`.
  - `AuthorizationException(FORBIDDEN, ..)`: Warning toast; the log event carries `ErrorCode = FORBIDDEN`.
  - `InvalidOperationException("internal detail")`: the toast equals `ErrorUnexpected + " " + Error.Reference(TESTID01)`,
    is at Error, and doesn't contain "internal detail". One Error event with the exception and `ErrorId = TESTID01`.
  - `DbUpdateException` wrapping a UNIQUE `SqliteException`: the toast equals the `Error.DuplicateRecord` text plus
    the reference.
  - `OperationCanceledException`, and an `AggregateException` of cancellations: no toast, no log event.
  - `Describe` returns the same `UserError` as `Report` and raises no toast.
  - An Expected exception with a blank message falls back to `ErrorUnexpected`.
- Existing tests: the `PageViewModelTests` failure path still reaches the sink, and the full suite is green.
- Decision D-EH3: the toast policy. Expected failures are now Warning, not Error. Raw messages are no longer shown for
  unexpected failures (this supersedes M12). The reference ID format.

### Task 5: Global handlers, startup and the bootstrap logger
- Objective:
  - Route the dispatcher and the startup catch through the policy.
  - Log from the first line of `OnStartup`.
  - Flush on a terminating `AppDomain` exception.
- Steps:
  1. New `src/Pencil2.App/Services/AppLogging.cs`:
     - `ConfigureFileSink(LoggerConfiguration, string logPath)` holds today's file settings: `Enrich.FromLogContext()`,
       `WriteTo.File(logPath, RollingInterval.Day, retainedFileCountLimit: 14, shared: false, InvariantCulture)`.
     - `ResolveLogPath(IConfiguration)` returns `Pencil2Options.FromConfiguration(c).LogPath()`.
     - `BootstrapConfiguration(string[] args)` mirrors the host's sources:
       `new ConfigurationBuilder().SetBasePath(Directory.GetCurrentDirectory()).AddJsonFile("appsettings.json", optional: true).AddEnvironmentVariables().AddCommandLine(args).Build()`.
     - `CreateBootstrapLogger(string[] args)` creates the log directory and returns
       `new LoggerConfiguration().MinimumLevel.Information()` + `ConfigureFileSink` + `.CreateBootstrapLogger()`.
  2. In `AppHostFactory.Create`, keep `ReadFrom.Configuration` and `ReadFrom.Services`, then call `ConfigureFileSink`.
     The host config and the bootstrap logger then can't drift apart.
  3. Make the first statement of `App.OnStartup` (before `base.OnStartup`) assign
     `Log.Logger = AppLogging.CreateBootstrapLogger(e.Args);`, wrapped in its own try/catch. On failure, keep the
     default logger and continue; startup must not fail because of logging.
     - Verified: `ReloadableLogger.Reload` disposes the bootstrap pipeline before building the host's pipeline, so the
       daily file is released and reused.
     - `Freeze()` throws if called twice. `AppHostFactory.Create` runs once per process, and no test calls it
       (verified).
  4. `AttachGlobalHandlers(Application app, ICommandErrorSink errors, ILocalizer localizer)`:
     - Dispatcher: set `e.Handled = true`. If `ExceptionTriage.IsRecoverable(e.Exception)`, call
       `errors.Report(e.Exception)` and return. Otherwise:
       - `UserError error = errors.Describe(e.Exception);`
       - `Log.Fatal("Fatal UI exception {ErrorId}; shutting down", error.ErrorId);`
       - show the existing RTL `MessageBox` with `FatalMessage(localizer, error)` (`Error.Fatal` + `ReferenceSuffix`)
       - `app.Shutdown(1)`
     - AppDomain:
       `Log.Fatal(e.ExceptionObject as Exception, "Unhandled AppDomain exception (terminating: {IsTerminating})", e.IsTerminating);`
       then `if (e.IsTerminating) Log.CloseAndFlush();`.
     - `TaskScheduler.UnobservedTaskException`: unchanged.
     - Update the call site in `App.OnStartup` to pass `ICommandErrorSink`.
  5. Delete `AppHostFactory.UnhandledMessage` and its two tests in `tests/Pencil2.App.Tests/Services/AppHostFactoryTests.cs`.
  6. Startup catch in `App.OnStartup`:
     - `UserError error = ErrorPresenter.Present(ex, localizer, Log.Logger, CommandErrorSink.NewErrorId);`, where
       `localizer` is `_host?.Services.GetService<ILocalizer>() ?? new ResxLocalizer()`.
     - Then `Log.Fatal("Startup failed {ErrorId}", error.ErrorId);`.
     - Then the `MessageBox` with `StartupFailureMessage(localizer, error)` (`Error.StartupFailed` + newline +
       `error.Message`).
     - Then `Shutdown(1)`. This removes the hard-coded `"تعذر تشغيل البرنامج:\n" + ex.Message`.
  7. Make `FatalMessage` and `StartupFailureMessage` `internal static` on `AppHostFactory`, so they can be tested.
- Tests:
  - `ResolveLogPath` matches with and without `DbPath`.
  - `BootstrapConfiguration(["--DbPath=X:\\a\\pencil2.db"])` resolves `X:\a\logs\pencil2-.log`.
  - `FatalMessage` and `StartupFailureMessage` text for Expected and Unexpected errors: Expected shows the message,
    Unexpected shows the reference and no exception text.
- Manual demo, which can't be automated without a WPF `Application`. Record the result in `status.md`:
  - Temporarily throw in `SingleInstanceService.TryAcquire`. The log folder now has a `Startup failed {ErrorId}`
    entry, and the dialog shows the same ID.
  - Remove the throw. A normal start writes one daily file, not a `_001` file.
- Decision D-EH4: bootstrap logging, the fatal and startup message texts, and the AppDomain flush.

### Task 6: No lost messages before the shell exists
- Objective: Warning and Error toasts raised while nothing listens to `ToastRaised` show a modal dialog. Info and
  Success toasts are logged at Debug and dropped.
- Steps in `src/Pencil2.App/Services/Messaging.cs`:
  - In `WpfMessageService`, add `internal Action<string, MessageSeverity>? NoSurfaceFallback { get; set; }` and
    `public void EnableDialogFallback() => NoSurfaceFallback = ShowFallbackDialog;`.
  - `Toast` copies `ToastRaised` to a local. If it's not null, invoke it. Otherwise call `NoSurfaceFallback`, if set.
    The `LoadingHandle` path keeps raising the event directly.
  - `ShowFallbackDialog`:
    - Info and Success: `Log.Debug` and return.
    - Warning and Error: `RunOnUi` → `CreateDialog()`, configured with the title `Dialog.ErrorTitle` or
      `Dialog.WarningTitle`, the message, no detail, `DialogSeverity.Danger` or `Warning`, `wide: false`, and one button
      `new DialogButton(localizer.GetString("DialogConfirmInfo"), Primary: true, IsDefault: true, IsCancel: true)`.
      Then `ShowDialog()`.
  - `CreateDialog` owner: prefer the first window in `Application.Current.Windows` with `IsActive`. Otherwise use
    `MainWindow` only if `IsVisible`. Otherwise use no owner and center on screen. Before the shell, `MainWindow` can
    be a closed Unlock or Setup window, and assigning a closed window as owner throws.
  - In `App.OnStartup`, right after `AttachGlobalHandlers`, add
    `if (messages is WpfMessageService wpf) { wpf.EnableDialogFallback(); }`.
  - The fallback is opt-in, so tests that build `WpfMessageService` (directly or through `TestHost`) never open modal
    dialogs. A test run can contain a WPF `Application` created by another test (see the D-HP15 note), so this
    matters.
- Tests (through the internal property with a recording delegate):
  - With no subscriber, Warning and Error reach the fallback and Info and Success don't.
  - With a subscriber, the fallback is never called.
  - With the fallback unset, a toast with no subscriber is a no-op (today's behavior).
- Manual demo: in first-run setup, enter a 3-character password. A Warning dialog shows
  «كلمة المرور مطلوبة (8 أحرف على الأقل)». This needs Tasks 2 and 8 (SetupViewModel) to be in place.
- Decision D-EH5: the pre-shell dialog fallback and the dialog owner selection.

### Task 7: Guard every sync command
- Objective: add `GuardedSyncCommand` (both overloads) to `PageViewModel`, and convert all 17 direct toolkit command
  constructions. Then add a source-scan test so new ones can't appear.
- Sites, all in `PageViewModel` subclasses:
  - `ImportCenter/ImportCenterViewModel.cs`: `_pickFileCommand`, `_exportReportCommand`, `_copyReportCommand`,
    `_skipDepartedCommand`.
  - `Teachers/TeachersViewModel.cs`: `_toggleSurplusOnlyCommand`, `_nextPageCommand`, `_prevPageCommand`,
    `_goToPageCommand` (`<object?>`), `ClearFiltersCommand`.
  - `Teachers/TeacherEditorViewModel.cs`: `_cancelCommand`, `_newCommand`.
  - `Teachers/TeacherDetailViewModel.cs`: `CloseCommand`.
  - `Students/StudentsStatusViewModel.cs`: `BrowseExportPathCommand`.
  - `Shell/ShellViewModel.cs`: `ToggleThemeCommand`, `ToggleSidebarCommand`, `GroupCommand` (`<SidebarGroup?>`),
    `DismissToastCommand` (`<ToastItem?>`).
- Keep each `canExecute` exactly as it is, and the field and property types compatible (`IRelayCommand`/`IRelayCommand<T>`).
- Architecture test, in `tests/Pencil2.App.Tests/Architecture/MvvmArchitectureTests.cs`:
  - Add `NoDirectToolkitCommandConstruction` with the regex `\bnew\s+(?:[\w.]+\.)?(?:Async)?RelayCommand\b` over
    `src/Pencil2.App`.
  - Its allowlist contains only `src/Pencil2.App/Common/Mvvm/PageViewModel.cs`, with the exact count after this task,
    and the decision `D-EH6`.
  - Change `AssertDecisions` to accept the `D-HP` and `D-EH` prefixes, and include the new allowlist in
    `EveryAllowanceNamesADecisionAndStillMatchesTheSource`.
- Tests:
  - A `GuardedSyncCommand` whose body throws reaches the sink, and the command can still execute.
  - An `OperationCanceledException` is not reported.
  - The generic overload passes the parameter through.
  - An ImportCenter test: an `ExportReport` failure (inject a throwing exporter or file seam, if one exists; otherwise
    test through `GuardedSyncCommand` directly) is reported, not rethrown.
- Decision D-EH6: all commands are guarded, sync included.

### Task 8: Sweep the local catch blocks
- Objective: every UI-reaching catch logs through the policy and shows policy text.
- Raw toasts → `ReportError(ex)`. Replace `_prompts.Toast(ex.Message, isError: true)` and keep everything else in the
  block:
  - `Students/StudentFilesViewModel.cs`: 52, 65, 79
  - `Students/StudentEditorViewModel.cs`: 196, 238. The `StudentValidationException` catch at line 141 stays: it is
    inline field validation.
  - `Students/StudentCardViewModel.cs`: 109
  - `Students/StudentsStatusViewModel.cs`: 139, 164, 186
  - `Students/StudentsListViewModel.cs`: 509, 545, 591
  - `Students/StudentMovementsViewModel.cs`: 79, 94
  - `Settings/UsersAdminViewModel.cs`: 64, 79, 97, 118, 131, 158
  - `Settings/SetupViewModel.cs`: 111, 124, 131, 149
  - `Settings/SchoolIdentityViewModel.cs`: 128, 159
- Raw inline status → `UserError error = DescribeError(ex);`, then show `error.Message`. If
  `error.Kind == ErrorKind.Cancelled`, leave the status unchanged.
  - `ImportCenter/ImportCenterViewModel.cs`, around lines 585 and 652. The second block also toasts: keep that toast,
    but with `error.Message`.
  - `UnresolvedWorklist/UnresolvedWorklistViewModel.cs`: 119, 141, 162, 177
  - `StageRules/StageRulesViewModel.cs`: 451, 482, 508, 867
  - `Staff/StaffViewModel.cs`: 96
  - `Common/PrintPreviewService.cs`: 92, 113. This is not a view model: inject `ICommandErrorSink` and return
    `errors.Describe(ex).Message`. It is registered transient in `SharedBlocksComposition`. Update the
    `PrintPreviewServiceTests` constructor calls.
- Friendly copy with no log → add `DescribeError(ex)` and keep the page copy. Append `error.ReferenceSuffix`; for an
  Expected kind, show `error.Message` instead.
  - `Dashboard/DashboardViewModel.cs:151` (`ErrorMessage = LoadErrorMessage`)
  - `Teachers/TeachersViewModel.cs:238`
  - `Students/StudentsListViewModel.cs:394` (load: keep the inline texts, and keep the generic toast but append the
    suffix) and `:473` (card)
  - `Startup/LoginViewModel.cs:85`: replace the hard-coded `"حدث خطأ غير متوقع"` and `Log.Error` with
    `ErrorMessage = DescribeError(ex).Message`. Update
    `LoginViewModelTests.LoginAsyncWhenServiceThrowsUnexpectedlyShowsTheGenericMessage`: assert one `Described`
    entry, and that `ErrorMessage` equals what the sink returned.
- Leave these alone; they log already or are not UI paths: `Session.cs:222`, `StartupCoordinator.cs` lines
  148/173/194/234, `ShutdownCoordinator`, `App.BackupOnExit`, `Debouncer` (already reports to the sink),
  `PageViewModel`, `AppServices.cs:236`, and the `failure.Message` uses of result types in `TeacherEditorViewModel`
  and `TeacherDetailViewModel`.
- Narrow the empty and bare catches. They stay best-effort, but stop catching everything:
  - `Services/Messaging.cs` lines 142 and 207 (`catch { }` around `dialog.Close()`) →
    `catch (InvalidOperationException) { /* already closing */ }`.
  - In Application:
    - `ImportCenter/ImportNormalizer.cs` 187 and 210 → `catch (ArgumentOutOfRangeException)`
    - `ImportCenter/ImportPipeline.cs:254` and `ImportCenter/MassarTemplateMatcher.cs:95` → catch only the exception
      types their try bodies can throw (read each body; expect `IOException`/`UnauthorizedAccessException` and the
      parse exceptions). Keep the existing fallback.
- Architecture test `NoRawExceptionMessagesInTheUi`:
  - Regex `\b(?:ex|exception)\.Message\b` over `src/Pencil2.App`.
  - The allowlist holds only the files that must read it after this task (expected: `Common/Errors/ErrorPresenter.cs`
    if it names the variable that way, and `Startup/StartupCoordinator.cs` for the unlock loop). Each entry has a
    count and a D-EH7 reason. Comments are already stripped by the scan.
- Tests:
  - The Students and Settings failure-path tests (D-HP12) asserted toasts on a fake `IUserPrompts`. Change them to
    assert `RecordingErrorSink.Reported` contains the thrown exception, and keep the busy-reset assertions.
  - Add a `SetupViewModel` test: `CreateAdminAsync` with a short password reports a `BusinessRuleException`.
  - Add a `DashboardViewModel` test: a load failure logs through `Describe` and keeps `LoadErrorMessage` as the
    prefix.
- Done when:
  - `rg -n "ex\.Message" dotnet/src/Pencil2.App` shows only allowlisted lines.
  - `rg -n "isError: true" dotnet/src/Pencil2.App` shows no `ex.Message` argument.
  - The suite is green.
- Decision D-EH7: the local catch policy, with inline pages carrying the reference suffix.

### Task 9: Close-out docs
- `status.md`: one line per task, with test counts before and after, and the results of the manual demos from
  Tasks 5 and 6.
- `decisions.md`: D-EH1 to D-EH7 complete.
- `risks.md`: add "unexpected failures now hide exception text from users; support relies on reference IDs in
  `<DataDir>\logs`", with the log path.
- `hardening-plan.md`, Out of scope: point the "unified `Result<T>` and error-code registry" line to this plan as
  partial progress. The registry itself stays out of scope.

## Out of scope (tracked for a later pass)
- A unified `Result<T>` and error-code registry.
- Moving the existing hard-coded Arabic literals in C# and XAML to resx. Only new or changed message texts go to resx.
- `KeyUnlockException` messages are English and are shown as-is in `UnlockWindow` (`StartupCoordinator` unlock
  loop). They should get codes and localized text.
- Selecting or copying the reference ID from a toast. Error and Warning toasts already stay until dismissed.
- Logging in Application, Domain and Infrastructure. They have none today; they throw and the App logs.
- Crash reporting or telemetry upload.

## Risks
- Hiding exception text can hide a useful message that was thrown with a generic type. Mitigated by the Task 2
  inventory and its re-run grep. Any later miss is fixed by changing the throw to a `UserFacingException`, not by
  showing raw text again.
- Modal fallback dialogs in tests: avoided by making the fallback opt-in (`EnableDialogFallback` is called only in
  `App.OnStartup`).
- Bootstrap logger lifecycle: `ReloadableLogger.Freeze` throws on a second host build. That holds only while
  `AppHostFactory.Create` runs once per process, so keep tests from calling it.
- Toast severity: expected failures move from Error to Warning. That's intended (D-EH3), but it changes what users
  see.
