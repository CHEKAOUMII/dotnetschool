# Settings.Views

## Overview

Provides WPF user control views for school identity customization, setup wizards, and user account administration (`Pencil2.App.Settings.Views`).

## Interface

- `[SchoolIdentityView.xaml.cs:SchoolIdentityView]` — `public partial class SchoolIdentityView : UserControl` parameterless constructor.
- `[SetupView.xaml.cs:SetupView]` — `public partial class SetupView : UserControl` parameterless constructor.
- `[UsersAdminView.xaml.cs:UsersAdminView]` — `public partial class UsersAdminView : UserControl` parameterless constructor.

## Invariants

- `[SchoolIdentityView.xaml:SchoolIdentityView]` — Root layout enforces `FlowDirection="RightToLeft"`.
- `[SetupView.xaml:SetupView]` — Root layout enforces `FlowDirection="RightToLeft"`.
- `[UsersAdminView.xaml:UsersAdminView]` — Root layout enforces `FlowDirection="RightToLeft"`.

## Side Effects

- `[SchoolIdentityView.xaml.cs:SchoolIdentityView]` — Invokes `InitializeComponent()` to load and build the XAML visual tree.
- `[SetupView.xaml.cs:SetupView]` — Invokes `InitializeComponent()` to load and build the XAML visual tree.
- `[UsersAdminView.xaml.cs:UsersAdminView]` — Invokes `InitializeComponent()` to load and build the XAML visual tree.

## Verification

- Run: `dotnet test dotnet/tests/Pencil2.App.Tests/Pencil2.App.Tests.csproj`
