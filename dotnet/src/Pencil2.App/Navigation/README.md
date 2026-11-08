# Navigation

## Overview

Provides page registration, navigation routing, role-based access control, dirty-page confirmation guards, stage/cycle switching calculations, and container-backed view-model activation (`Pencil2.App.Navigation`).

## Interface

- `[Navigation.cs:PageCycleScope]` — `public enum PageCycleScope` (`All`, `ActiveCycle`, `CarveOut`).
- `[Navigation.cs:PageDescriptor]` — `public sealed record PageDescriptor(string Id, string TitleKey, IReadOnlySet<string> Roles, PageCycleScope CycleScope)`.
- `[Navigation.cs:IPageAccessStore]` — `public interface IPageAccessStore` exposing `GetPageRolesAsync` and `GetAllAsync`.
- `[Navigation.cs:PageRegistry]` — `public sealed class PageRegistry` exposing `CanAccess`, `CanAccessAsync`, `GetAllowedPages`, and `LoadOverridesAsync`.
- `[Navigation.cs:IPageActivation]` — `public interface IPageActivation` exposing `Task ActivateAsync(CancellationToken ct = default)`.
- `[Navigation.cs:INavigationTarget]` — `public interface INavigationTarget` exposing `NavigationParameter` and `SetNavigationParameter(object? parameter)`.
- `[Navigation.cs:IDirtyAware]` — `public interface IDirtyAware` exposing `bool IsDirty` and `string DirtyMessageKey`.
- `[Navigation.cs:INavigationService]` — `public interface INavigationService` exposing navigation state, `CanLeaveAsync`, `NavigateAsync`, `RefreshAsync`, and `GoBackAsync`.
- `[Navigation.cs:NavigationService]` — `public sealed class NavigationService : INavigationService`.
- `[Navigation.cs:CycleOption]` — `public sealed record CycleOption(string CycleCode, string Label, bool IsSupported, bool IsSelected, bool IsDisabled)`.
- `[Navigation.cs:StageSwitcherState]` — `public enum StageSwitcherState` (`Hidden`, `OneSupported`, `Multiple`).
- `[Navigation.cs:StageSwitcher]` — `public static class StageSwitcher` exposing `Build(...)`.
- `[PageRegistrations.cs:PageViewEntry]` — `public sealed record PageViewEntry(string PageId, Type ViewModelType, Type ViewType, IReadOnlyList<Type>? portTypes = null)`.
- `[PageRegistrations.cs:PageRegistrations]` — `public static class PageRegistrations` exposing static catalog `All`.
- `[PageViewModelFactory.cs:CycleCodeAttribute]` — `public sealed class CycleCodeAttribute : Attribute`.
- `[PageViewModelFactory.cs:PageViewModelFactory]` — `public static class PageViewModelFactory` exposing `Create` and `RequiresCycleCode`.

## Invariants

- `[Navigation.cs:PageRegistry.CanAccessAsync]` — Grants unconditional access to `developer` and `admin` roles; checks effective roles (database overrides or default permissions) for all other roles.
- `[Navigation.cs:NavigationService.CanLeaveAsync]` — Prompts user confirmation through `IMessageService.ConfirmAsync` whenever the current view-model implements `IDirtyAware` and reports `IsDirty == true` or when `ITimetableWorkspaceSession.IsDirty == true`.
- `[Navigation.cs:NavigationService.NavigateCoreAsync]` — Replaces current view-model, updates navigation history, disposes superseded instance if `IDisposable`, and preserves navigation parameters.
- `[PageViewModelFactory.cs:PageViewModelFactory.Create]` — Enforces constructor parameter injection of active cycle code when marked with `[CycleCode]` or named `cycleCode`.

## Side Effects

- `[Navigation.cs:NavigationService.NavigateCoreAsync]` — Fires the `Navigated` event and disposes replaced view-model instances.
- `[Navigation.cs:PageRegistry.LoadOverridesAsync]` — Updates internal memory cache of page role overrides from `IPageAccessStore`.

## Verification

- Run: `dotnet test dotnet/tests/Pencil2.App.Tests/Pencil2.App.Tests.csproj`
