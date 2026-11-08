# Startup

## Overview

Coordinates application bootstrapping, database key unlocking (DPAPI, password, or recovery key), EF Core schema migrations, first-run wizard setup, remembered user logins, and authentication dialogs (`Pencil2.App.Startup`).

## Interface

- `[StartupCoordinator.cs:UnlockMode]` — `public enum UnlockMode` (`Password`, `RecoveryKey`).
- `[StartupCoordinator.cs:UnlockAttempt]` — `public sealed record UnlockAttempt(UnlockMode Mode, string Secret)`.
- `[StartupCoordinator.cs:StartupCoordinator]` — `public sealed class StartupCoordinator` exposing `UnlockKeyAsync`, `RunMigrationsAsync`, `CheckFirstRunAsync`, `AuthenticateAsync`, and `ProvisionSchoolYearAsync`.
- `[StartupCoordinator.cs:FirstRunSetupService]` — `public sealed class FirstRunSetupService : IFirstRunSetup`.
- `[LoginViewModel.cs:LoginRequest]` — `public sealed record LoginRequest(string Password, bool RememberMe)`.
- `[LoginViewModel.cs:PasswordChangeRequest]` — `public sealed record PasswordChangeRequest(string OldPassword, string NewPassword, string ConfirmPassword)`.
- `[LoginViewModel.cs:LoginViewModel]` — `public sealed class LoginViewModel : PageViewModel`.
- `[RememberedLogin.cs:RememberedLogin]` — `public sealed class RememberedLogin` exposing `Load()` and `Save(string? userName)`.
- `[WpfRecoveryKeyPrompt.cs:WpfRecoveryKeyPrompt]` — `public sealed class WpfRecoveryKeyPrompt(ILocalizer localizer) : IRecoveryKeyPrompt`.
- `[RecoveryKeyWindow.cs:RecoveryKeyWindow]` — `public sealed class RecoveryKeyWindow : Window`.
- `[LoginWindow.xaml.cs:LoginWindow]` — `public partial class LoginWindow : Window, IDisposable`.
- `[SetupWindow.xaml.cs:SetupWindow]` — `public partial class SetupWindow : Window`.
- `[UnlockWindow.xaml.cs:UnlockWindow]` — `public partial class UnlockWindow : Window`.

## Invariants

- `[StartupCoordinator.cs:StartupCoordinator.UnlockKeyAsync]` — Tries DPAPI automatic key unlock first; if unavailable, requires valid `UnlockAttempt` secret (password or 32-character recovery key).
- `[StartupCoordinator.cs:StartupCoordinator.RunMigrationsAsync]` — Applies EF Core migrations sequentially before executing reference data and lookup seeders.
- `[RememberedLogin.cs:RememberedLogin.Save]` — Stores only plain-text username in `%LOCALAPPDATA%\Pencil2\login.json` and deletes file if username is empty (never persists passwords).
- `[WpfRecoveryKeyPrompt.cs:WpfRecoveryKeyPrompt.PromptAsync]` — Enforces invocation on the application's UI dispatcher thread.

## Side Effects

- `[StartupCoordinator.cs:StartupCoordinator.RunMigrationsAsync]` — Modifies database schema and writes initial lookup data rows to SQLite.
- `[RememberedLogin.cs:RememberedLogin.Save]` — Writes or deletes the login JSON file on disk.
- `[LoginWindow.xaml.cs:LoginWindow]`, `[SetupWindow.xaml.cs:SetupWindow]`, `[UnlockWindow.xaml.cs:UnlockWindow]` — Constructs XAML visual trees and manages modal window display.

## Verification

- Run: `dotnet test dotnet/tests/Pencil2.App.Tests/Pencil2.App.Tests.csproj`
