# Settings.Views

## Overview

Provides WPF user control views for school identity customization, setup wizards, and user account administration (`Pencil2.App.Settings.Views`).

## Interface

- `[SchoolIdentityView.xaml.cs:SchoolIdentityView]` — `public partial class SchoolIdentityView : UserControl` with parameterless constructor `SchoolIdentityView()`; binds `SchoolIdentityViewModel` commands (`LoadCommand`, `SaveCommand`, `ChooseMinistryLogoCommand`, `RemoveMinistryLogoCommand`, `ResetMinistryLogoScaleCommand`, `ChooseSealCommand`, `RemoveSealCommand`, `ResetSealScaleCommand`, `ChooseLogoCommand`, `RemoveLogoCommand`, `ResetLogoScaleCommand`) and identity/preview properties in `[SchoolIdentityView.xaml:PageScaffold]`.
- `[SetupView.xaml.cs:SetupView]` — `public partial class SetupView : UserControl` with parameterless constructor `SetupView()`; binds `SetupViewModel` properties and commands (`CheckRequiredCommand`, `CreateAdminCommand`, `GenerateKeyCommand`, `ConfirmKeySavedCommand`) in `[SetupView.xaml:PageScaffold]`.
- `[UsersAdminView.xaml.cs:UsersAdminView]` — `public partial class UsersAdminView : UserControl` with parameterless constructor `UsersAdminView()`; binds `UsersAdminViewModel` properties, `UsersAdminViewModel.AvailableRoles`, and commands (`LoadCommand`, `CreateCommand`) in `[UsersAdminView.xaml:PageScaffold]`.

## Invariants

- `[SchoolIdentityView.xaml:UserControl]` — Root layout enforces `FlowDirection="RightToLeft"`, while `SchoolCode`, `SchoolYear`, and scale percentage labels override `FlowDirection="LeftToRight"`.
- `[SchoolIdentityView.xaml:SchoolYear]` — `SchoolYear` `TextBox` is strictly read-only (`Mode=OneWay`, `IsReadOnly="True"`).
- `[SchoolIdentityView.xaml:Slider]` — `MinistryLogoScale`, `SealScale`, and `LogoScale` sliders constrain values to `Minimum="30"`, `Maximum="250"`, `TickFrequency="5"`.
- `[SchoolIdentityView.xaml:CanWrite]` — Editing and image-mutation controls are gated by `IsEnabled="{Binding CanWrite}"` and text fields by `IsReadOnly="{Binding IsReadOnly}"`.
- `[SetupView.xaml:UserControl]` — Root layout enforces `FlowDirection="RightToLeft"`, while `AdminEmail` overrides `FlowDirection="LeftToRight"`.
- `[SetupView.xaml.cs:AdminPassword_Changed]` — Forwards `PasswordBox.Password` only when `DataContext` is `SetupViewModel` and `sender` is `PasswordBox`.
- `[UsersAdminView.xaml:UserControl]` — Root layout enforces `FlowDirection="RightToLeft"`, while `NewEmail` overrides `FlowDirection="LeftToRight"`.
- `[UsersAdminView.xaml:DataGrid]` — `Users` `DataGrid` enforces `AutoGenerateColumns="False"` and `IsReadOnly="True"`.
- `[UsersAdminView.xaml.cs:OnDataContextChanged]` — Detaches `PropertyChanged` from any previous `_viewModel` before attaching to a new `UsersAdminViewModel`.
- `[UsersAdminView.xaml.cs:OnViewModelPropertyChanged]` — Clears `NewPasswordBox` whenever `UsersAdminViewModel.NewPassword` becomes `null` or empty so the secret does not linger on screen.

## Side Effects

- `[SchoolIdentityView.xaml.cs:SchoolIdentityView]` — Invokes `InitializeComponent()` to load and build the XAML visual tree; two-way/property-changed bindings mutate bound view-model properties on user input.
- `[SetupView.xaml.cs:SetupView]` — Invokes `InitializeComponent()`; `[SetupView.xaml.cs:AdminPassword_Changed]` mutates `SetupViewModel.AdminPassword` on `PasswordChanged`.
- `[UsersAdminView.xaml.cs:UsersAdminView]` — Invokes `InitializeComponent()`; `[UsersAdminView.xaml.cs:OnDataContextChanged]` subscribes/unsubscribes `PropertyChanged`, `[UsersAdminView.xaml.cs:OnPasswordChanged]` mutates `UsersAdminViewModel.NewPassword`, and `[UsersAdminView.xaml.cs:OnViewModelPropertyChanged]` calls `NewPasswordBox.Clear()`.

## Verification

- Run: `dotnet test dotnet/tests/Pencil2.App.Tests/Pencil2.App.Tests.csproj`
