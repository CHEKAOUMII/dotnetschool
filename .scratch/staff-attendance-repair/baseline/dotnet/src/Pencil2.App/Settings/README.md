# Settings

## Overview

Manages institutional settings, school identity metadata, administrative user accounts, and first-run application setup wizardry (`Pencil2.App.Settings`).

## Interface

- `[SchoolIdentityViewModel.cs:SchoolIdentityViewModel]` — `public sealed class SchoolIdentityViewModel : PageViewModel, IPageActivation` managing institution name, code, contact info, and cycles.
- `[SetupViewModel.cs:SetupViewModel]` — `public sealed class SetupViewModel : PageViewModel` guiding first-time initialization and credential setup.
- `[UsersAdminViewModel.cs:UsersAdminViewModel]` — `public sealed class UsersAdminViewModel : PageViewModel, IPageActivation` managing user accounts, passwords, and assigned roles.

## Invariants

- `[SchoolIdentityViewModel.cs:SchoolIdentityViewModel.SaveAsync]` — Validates mandatory identity fields and supported cycle assignments prior to persistence.
- `[UsersAdminViewModel.cs:UsersAdminViewModel]` — Enforces admin privilege requirements for account creation and password resets.

## Side Effects

- `[SchoolIdentityViewModel.cs:SchoolIdentityViewModel.SaveAsync]` — Persists institutional identity configuration in the database.
- `[UsersAdminViewModel.cs:UsersAdminViewModel]` — Mutates user records and hashed authentication credentials in SQLite.

## Subdirectories & Boundaries

- Views: [Views](./Views/README.md) — WPF user controls for school identity configuration, setup wizards, and user management.

## Verification

- Run: `dotnet test dotnet/tests/Pencil2.App.Tests/Pencil2.App.Tests.csproj`
