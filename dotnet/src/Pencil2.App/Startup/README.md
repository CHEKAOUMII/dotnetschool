# Startup

## Overview

Coordinates application bootstrapping, database key unlocking (DPAPI, password, or recovery key), EF Core schema migrations, first-run wizard setup, remembered user logins, and authentication dialogs (`Pencil2.App.Startup`).

## Interface

- `[StartupCoordinator.cs:UnlockMode]` — `public enum UnlockMode { Password, RecoveryKey }`.
- `[StartupCoordinator.cs:UnlockAttempt]` — `public sealed record UnlockAttempt(UnlockMode Mode, string Secret)`.
- `[StartupCoordinator.cs:StartupCoordinator]` — `public sealed class StartupCoordinator` exposing `EncryptionEnabled`, `KeyFileMissing`, `UnlockAsync`, `MigrateAsync`, `SeedLookupsAsync`, `EnsureYearRulesAsync`, and `HasAnyUserAsync`.
- `[StartupCoordinator.cs:FirstRunSetupService]` — `public sealed class FirstRunSetupService : IFirstRunSetup` exposing `IsSetupRequiredAsync`, `CreateInitialAdminAsync`, `GenerateRecoveryKeyAsync`, and `ConfirmRecoveryKeySavedAsync`.
- `[LoginViewModel.cs:LoginRequest]` — `public sealed record LoginRequest(string Password, bool RememberMe)`.
- `[LoginViewModel.cs:PasswordChangeRequest]` — `public sealed record PasswordChangeRequest(string CurrentPassword, string NewPassword, string ConfirmPassword)`.
- `[LoginViewModel.cs:LoginViewModel]` — `public sealed class LoginViewModel : PageViewModel` exposing `Username`, `RememberMe`, `ErrorMessage`, `LoginCommand`, `ChangePasswordCommand`, `LoginAsync`, `ChangePasswordAsync`, and events `LoginSucceeded`, `LoginFailed`, `PasswordChangeRequired`, `PasswordChangeFailed`.
- `[RememberedLogin.cs:RememberedLogin]` — `public sealed class RememberedLogin` exposing `Load()` and `Save(string? userName)`.
- `[WpfRecoveryKeyPrompt.cs:WpfRecoveryKeyPrompt]` — `public sealed class WpfRecoveryKeyPrompt(ILocalizer localizer) : IRecoveryKeyPrompt`.
- `[RecoveryKeyWindow.cs:RecoveryKeyWindow]` — `public sealed class RecoveryKeyWindow : Window` exposing `RecoveryKey`.
- `[LoginWindow.xaml.cs:LoginWindow]` — `public partial class LoginWindow : Window, IDisposable`.
- `[SetupWindow.xaml.cs:SetupWindow]` — `public partial class SetupWindow : Window`.
- `[UnlockWindow.xaml.cs:UnlockWindow]` — `public partial class UnlockWindow : Window` exposing `Result`.

## Invariants

- `[StartupCoordinator.cs:UnlockAsync]` — Returns `true` immediately if `!EncryptionEnabled || KeyFileMissing || _keySource.IsProvisioned`; otherwise prompts in a loop until DPAPI/password/recovery unlock succeeds or prompt returns `null`.
- `[StartupCoordinator.cs:MigrateAsync]` — Refuses superseded schema-integrity migrations with `SCHEMA_SUPERSEDED_INTEGRITY_MIGRATION` and other unrecognized migrations with `SCHEMA_UNKNOWN_MIGRATION` before creating a backup or applying changes. Existing databases with pending migrations require a pre-migration backup. A backup failure stops startup with `PRE_MIGRATION_BACKUP_FAILED`.
- `[StartupCoordinator.cs:EnsureYearRulesAsync]` — Provisions stage rules only when `schoolYear.Trim()` matches `SchoolYearCalendar.FromTimeProvider(_clock)`, never for historical or future years.
- `[StartupCoordinator.cs:FirstRunSetupService]` — `CreateInitialAdminAsync` enforces non-blank name, password length `>= 8`, and `SETUP_ALREADY_DONE` guard; `GenerateRecoveryKeyAsync` and `ConfirmRecoveryKeySavedAsync` require non-null `_keySource.Key` when `EncryptionEnabled` and zero key buffers in `finally`.
- `[LoginViewModel.cs:LoginViewModel]` — Trims `Username`; when `PasswordChangeRequired` is triggered, records `_pendingUserId` without raising `LoginSucceeded` or saving `RememberedLogin`; `ChangePasswordAsync` requires `_pendingUserId > 0` and ordinal password match.
- `[RememberedLogin.cs:RememberedLogin]` — Persists only trimmed `userName` (never passwords), treating blank usernames as absent.
- `[WpfRecoveryKeyPrompt.cs:PromptAsync]` — Validates non-whitespace `backupPath`, checks cancellation, and marshals `RecoveryKeyWindow` onto `Application.Current.Dispatcher`.
- `[LoginWindow.xaml:LoginWindow]`, `[SetupWindow.xaml:SetupWindow]`, `[UnlockWindow.xaml:UnlockWindow]`, `[RecoveryKeyWindow.cs:RecoveryKeyWindow]` — Enforce `FlowDirection="RightToLeft"` (`UnlockWindow.Ok_Click` and `RecoveryKeyWindow.Accept` reject blank secrets/keys).

## Side Effects

- `[StartupCoordinator.cs:MigrateAsync]` — Sweeps stale restore staging, marks database lifecycle open, and creates pre-migration backups. `SqliteMigrationRunner` applies EF Core migrations and restores foreign-key enforcement on the same connection before startup refreshes the calendar. `[StartupCoordinator.cs:SeedLookupsAsync]` runs `LookupSeeder`, `GradeAssessmentBackfill`, `AbsenceDayBackfill`, and `EnsureYearRulesAsync`.
- `[StartupCoordinator.cs:FirstRunSetupService]` — Initializes/rotates DPAPI/recovery keys under `_lifecycle.RunExclusiveAsync`, creates the initial admin user, and writes key-rotation backups.
- `[RememberedLogin.cs:Save]` — Writes or deletes JSON `{ userName }` at `%LOCALAPPDATA%\Pencil2\login.json` (swallowing IO errors).
- `[LoginViewModel.cs:LoginAsync]` / `ChangePasswordAsync` — Authenticates/changes password via `_login`, updates `RememberedLogin`, and emits status events.
- `[LoginWindow.xaml.cs:LoginWindow]`, `[SetupWindow.xaml.cs:SetupWindow]`, `[UnlockWindow.xaml.cs:UnlockWindow]`, `[RecoveryKeyWindow.cs:RecoveryKeyWindow]` — Build XAML/visual trees, clear password boxes on failure, and set `DialogResult = true` on completion.

## Verification

- Run: `dotnet test dotnet/tests/Pencil2.App.Tests/Pencil2.App.Tests.csproj`
