# SettingsMin

## Overview

Core application and school identity configuration settings, document branding snapshots, image inspection/normalization contracts, key-value storage validation, school year switching, and administrative user account management (`Pencil2.Application.SettingsMin`).

## Interface

- `[DocumentBrandingSnapshot.cs:DocumentBrandingSnapshot]` — `public sealed record DocumentBrandingSnapshot` capturing resolved branding text, PNG/JPEG image payloads, scale factors (`ResolvePixelSize`, `WithSeal`, `WithDocumentContext`, `FromIdentity`, `Empty`), and dimension defaults (`DefaultLogoBasePx`, `DefaultSealBasePx`, `DefaultSignatureMaxWidthPx`, `DefaultSignatureMaxHeightPx`).
- `[ISchoolIdentityStore.cs:ISchoolIdentityStore]` — `public interface ISchoolIdentityStore` (`GetAsync`, `SaveAsync`).
- `[SchoolIdentity.cs:SchoolIdentity]` — `public sealed record SchoolIdentity` (`DefaultScale = 100`, `MinScale = 30`, `MaxScale = 250`, `Defaults`, `ClampScale`, `ToMap`, `FromMap`) and `[SchoolIdentity.cs:SchoolIdentityKeys]` defining the 20 identity setting keys (`All`).
- `[SchoolIdentityImageInspector.cs:SchoolIdentityImageInspector]` — `public static class SchoolIdentityImageInspector` (`MaxFileBytes = 2097152`, `MaxDimensionPx = 4096`, `Inspect`, `TryDecodeBase64`, `StripOptionalDataUriPrefix`) and `[SchoolIdentityImageInspector.cs:SchoolIdentityImageInspection]`.
- `[SchoolIdentityService.cs:ISchoolIdentityService]` & `[SchoolIdentityService.cs:SchoolIdentityService]` — School identity orchestration (`GetAsync`, `SaveAsync`, `CaptureBrandingAsync`), `[SchoolIdentityService.cs:SchoolIdentitySaveCommand]`, `[SchoolIdentityService.cs:ISchoolIdentityImageNormalizer]`, and `[SchoolIdentityService.cs:SchoolIdentityImageResult]`.
- `[SettingsMinStores.cs:AllowedSettingsKeys]` — `public static class AllowedSettingsKeys` defining the 7 permitted settings keys (`All`).
- `[SettingsMinStores.cs:ISettingsStore]` — `public interface ISettingsStore` (`GetAsync`, `SetAsync`).
- `[SettingsMinStores.cs:SettingsMinService]` — `public sealed class SettingsMinService` (`GetAsync`, `SetAsync`, `SetSchoolYearAsync`, `GetCurrentSchoolYearAsync`).
- `[UserAdmin.cs:WellKnownRoles]` — `public static class WellKnownRoles` (`Allowed`, `WriteRoles`, `IsStorable`).
- `[UserAdmin.cs:UserAdminService]` — `public sealed class UserAdminService` managing accounts (`ListAsync`, `CreateAsync`, `SetRoleAsync`, `SetDisabledAsync`, `SetCycleAccessAsync`, `ResetPasswordAsync`).
- `[UserAdmin.cs:UserAdminDto]` & `[UserAdmin.cs:CreateUserRequest]` & `[UserAdmin.cs:PasswordResetResult]`.
- `[UserAdmin.cs:IUserAdminStore]` & `[UserAdmin.cs:IDatabaseKeyPasswordSlot]`.
- `[UserAdminException.cs:UserAdminException]` — `public sealed class UserAdminException : UserFacingException` (`UserNotFoundCode = "USER_NOT_FOUND"`).

## Invariants

- `[SchoolIdentity.cs:SchoolIdentity.ClampScale]` — Maps non-positive scale inputs to `DefaultScale` (`100`) and clamps positive scales to `[30, 250]`.
- `[SchoolIdentityImageInspector.cs:SchoolIdentityImageInspector.Inspect]` — Rejects empty buffers, payloads `> 2 MiB`, formats other than PNG (with `IHDR`) or JPEG (with valid `SOF` marker), and dimensions `<= 0` or `> 4096px`.
- `[SchoolIdentityService.cs:SchoolIdentityService.SaveAsync]` — Requires `Capability.SchoolSettingsWrite`; keeps unchanged image strings verbatim, clears whitespace to `string.Empty`, or validates and normalizes changed images via `ISchoolIdentityImageNormalizer.ValidateAndNormalizeToPng` (throwing `ApplicationValidationException("INVALID_SCHOOL_IDENTITY_IMAGE")` on failure) while preserving existing `SchoolYear` and `Signature` fields.
- `[SettingsMinStores.cs:SettingsMinService.SetAsync]` — Requires `Capability.SchoolSettingsWrite`, restricts keys strictly to `AllowedSettingsKeys.All` (throwing `ApplicationValidationException`), and enforces `SystemLogsRetentionDays` in `[365, 3650]` (`"SETTING_OUT_OF_RANGE"`).
- `[SettingsMinStores.cs:SettingsMinService.SetSchoolYearAsync]` — Requires `Capability.SchoolSettingsWrite` and validates school-year format via `StudentValidation.RequireSchoolYear`.
- `[UserAdmin.cs:UserAdminService]` — Requires `Capability.UserAdmin`, validates storable roles via `WellKnownRoles.IsStorable`, enforces password length `>= 8` on create/reset, enforces non-empty cycle access (`"LAST_USABLE_CYCLE"`), forbids disabling the current actor, and uses `LastAdminGate` (`SemaphoreSlim`) to prevent demoting or disabling the last active `Admin` (`"LAST_ADMIN"`).

## Side Effects

- `[SchoolIdentityService.cs:SchoolIdentityService]` — Reads and persists school identity maps via `ISchoolIdentityStore`, and invokes `ISchoolIdentityImageNormalizer` on changed non-empty images.
- `[SettingsMinStores.cs:SettingsMinService]` — Reads and writes configuration key-value pairs in `ISettingsStore`.
- `[UserAdmin.cs:UserAdminService]` — Creates, updates roles/disabled/cycle-access flags, and resets passwords (`mustChange: true`) in `IUserAdminStore`, and coordinates `IDatabaseKeyPasswordSlot` staging (inside `IUnitOfWork`) and post-commit promotion.

## Verification

- Run: `dotnet test dotnet/tests/Pencil2.Application.Tests/Pencil2.Application.Tests.csproj`
