# Settings

## Overview

Manages institutional settings, school identity metadata and branding images, administrative user accounts, and first-run application setup wizardry (`Pencil2.App.Settings`).

## Interface

- `[SchoolIdentityViewModel.cs:SchoolIdentityImageSlot]` — `public enum SchoolIdentityImageSlot` (`MinistryLogo`, `Seal`, `InstitutionLogo`).
- `[SchoolIdentityViewModel.cs:SchoolIdentityViewModel]` — `public sealed class SchoolIdentityViewModel : PageViewModel, IPageActivation` managing institution metadata, school year, branding logos/seal scales, `DraftSnapshot`, `PreviewDocument`, `LoadCommand`, `SaveCommand`, and asset choose/remove/reset commands.
- `[SetupViewModel.cs:SetupStep]` — `public enum SetupStep` (`Welcome`, `CreateAdmin`, `RecoveryKey`, `Done`).
- `[SetupViewModel.cs:IFirstRunSetup]` — `public interface IFirstRunSetup` exposing `IsSetupRequiredAsync`, `CreateInitialAdminAsync`, `GenerateRecoveryKeyAsync`, and `ConfirmRecoveryKeySavedAsync`.
- `[SetupViewModel.cs:SetupViewModel]` — `public sealed class SetupViewModel : PageViewModel` guiding first-time initialization, admin creation, and recovery key confirmation.
- `[UsersAdminViewModel.cs:UsersAdminViewModel]` — `public sealed class UsersAdminViewModel : PageViewModel` managing user accounts, passwords, disabled status, cycle access, and assigned roles (`AvailableRoles`).
- `[WpfSchoolIdentityImageService.cs:ISchoolIdentityImagePicker]` — `public interface ISchoolIdentityImagePicker` exposing `PickImageBytes(out string? errorMessage)`.
- `[WpfSchoolIdentityImageService.cs:WpfSchoolIdentityImagePicker]` — `public sealed class WpfSchoolIdentityImagePicker : ISchoolIdentityImagePicker`.
- `[WpfSchoolIdentityImageService.cs:WpfSchoolIdentityImageNormalizer]` — `public sealed class WpfSchoolIdentityImageNormalizer : ISchoolIdentityImageNormalizer` exposing `ValidateAndNormalizeToPng(ReadOnlySpan<byte>)`.
- Views: [Views](./Views/README.md) — WPF user controls for school identity configuration, setup wizards, and user management (`SchoolIdentityView`, `SetupView`, `UsersAdminView`).

## Invariants

- `[SchoolIdentityViewModel.cs:SchoolIdentityViewModel]` — Computes `CanWrite` once at construction via `AccessPolicy.IsAllowed(..., Capability.SchoolSettingsWrite)` (`IsReadOnly` is `!CanWrite`); `[SchoolIdentityViewModel.cs:SchoolIdentityViewModel.SaveAsync]` enforces `AccessPolicy.Require` and rethrows `AuthorizationException`; scale setters and `LoadAsync` clamp values via `SchoolIdentity.ClampScale`; `[SchoolIdentityViewModel.cs:SchoolIdentityViewModel.RefreshPreview]` builds `PreviewDocument` only on STA threads.
- `[SetupViewModel.cs:SetupViewModel]` — Gates `CreateAdminCommand`, `GenerateKeyCommand`, and `ConfirmKeySavedCommand` on `Step` (and `RecoveryKeySaved` for confirmation); clears `AdminPassword` after admin creation and `RecoveryKey` after recovery confirmation.
- `[UsersAdminViewModel.cs:UsersAdminViewModel]` — Always clears `NewPassword` in `finally` during `CreateAsync`, and requires confirmation via `_prompts.ConfirmAsync` before disabling a user or resetting a password.
- `[WpfSchoolIdentityImageService.cs:WpfSchoolIdentityImagePicker.PickImageBytes]` — Restricts file selection to single existing PNG/JPEG files within `SchoolIdentityImageInspector.MaxFileBytes`.
- `[WpfSchoolIdentityImageService.cs:WpfSchoolIdentityImageNormalizer.ValidateAndNormalizeToPng]` — Validates image via `SchoolIdentityImageInspector.Inspect`, converts to `Bgra32`, and iteratively downscales until encoded PNG size fits within `SchoolIdentityImageInspector.MaxFileBytes`.

## Side Effects

- `[SchoolIdentityViewModel.cs:SchoolIdentityViewModel.LoadAsync]` / `SaveAsync` — Reads and persists institutional identity configuration via `ISchoolIdentityService`, updates `DraftSnapshot`/`PreviewDocument`, and emits toasts.
- `[SchoolIdentityViewModel.cs:SchoolIdentityViewModel.ChooseAsset]` — Invokes `_imagePicker.PickImageBytes` and `_imageNormalizer.ValidateAndNormalizeToPng`; `[SchoolIdentityViewModel.cs:SchoolIdentityViewModel.SetTracked]` marks the view-model dirty and refreshes preview.
- `[SetupViewModel.cs:SetupViewModel]` — Calls `IFirstRunSetup` steps (`IsSetupRequiredAsync`, `CreateInitialAdminAsync`, `GenerateRecoveryKeyAsync`, `ConfirmRecoveryKeySavedAsync`), updates `Step`, and emits toasts.
- `[UsersAdminViewModel.cs:UsersAdminViewModel]` — Calls `UserAdminService` (`ListAsync`, `CreateAsync`, `SetRoleAsync`, `SetDisabledAsync`, `SetCycleAccessAsync`, `ResetPasswordAsync`) to mutate SQLite user records/credentials and reloads `Users`.
- `[WpfSchoolIdentityImageService.cs:WpfSchoolIdentityImagePicker.PickImageBytes]` — Opens WPF `OpenFileDialog` and reads selected file bytes from disk.

## Subdirectories & Boundaries

- Views: [Views](./Views/README.md) — WPF user controls for school identity configuration, setup wizards, and user management.

## Verification

- Run: `dotnet test dotnet/tests/Pencil2.App.Tests/Pencil2.App.Tests.csproj`
