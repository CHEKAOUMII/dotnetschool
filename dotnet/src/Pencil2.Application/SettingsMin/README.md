# SettingsMin

## Overview

Core application and school identity configuration settings, key-value storage validation, school year switching, and administrative user account management (`Pencil2.Application.SettingsMin`).

## Interface

- `[SchoolIdentity.cs:SchoolIdentity]` — `public sealed record SchoolIdentity` with constants `SchoolIdentityKeys` and `ISchoolIdentityStore`.
- `[SettingsMinStores.cs:AllowedSettingsKeys]` — `public static class AllowedSettingsKeys` defining permitted settings keys.
- `[SettingsMinStores.cs:ISettingsStore]` — `public interface ISettingsStore` (`GetAsync`, `SetAsync`).
- `[SettingsMinStores.cs:SettingsMinService]` — `public sealed class SettingsMinService` (`GetAsync`, `SetAsync`, `SetSchoolYearAsync`).
- `[UserAdmin.cs:UserAdminService]` — `public sealed class UserAdminService` managing accounts (`ListUsersAsync`, `CreateUserAsync`, `ToggleActiveAsync`, `ResetPasswordAsync`, `DeleteUserAsync`).
- `[UserAdmin.cs:UserAdminDto]` & `[UserAdmin.cs:CreateUserRequest]` & `[UserAdmin.cs:PasswordResetResult]`.
- `[UserAdmin.cs:IUserAdminStore]` & `[UserAdmin.cs:IDatabaseKeyPasswordSlot]`.
- `[UserAdminException.cs:UserAdminException]` — `public class UserAdminException : UserFacingException`.

## Invariants

- `[SettingsMinStores.cs:SettingsMinService.SetAsync]` — Requires `Capability.SchoolSettingsWrite` and restricts keys strictly to `AllowedSettingsKeys.All`, throwing `ApplicationValidationException` on unrecognized keys.
- `[SettingsMinStores.cs:SettingsMinService.SetSchoolYearAsync]` — Requires `Capability.SchoolSettingsWrite` and validates school-year format via `SchoolYearValidator.Validate`.
- `[UserAdmin.cs:UserAdminService]` — Requires `Capability.UserAdmin`, validates role definitions against `WellKnownRoles`, and prevents deactivating or deleting the last active system administrator.

## Side Effects

- `[SettingsMinStores.cs:SettingsMinService]` — Modifies configuration key-value pairs in `ISettingsStore`.
- `[UserAdmin.cs:UserAdminService]` — Creates, modifies, resets passwords, and deletes user records in `IUserAdminStore` and security credential slots.

## Verification

- Run: `dotnet test dotnet/tests/Pencil2.Application.Tests/Pencil2.Application.Tests.csproj`
