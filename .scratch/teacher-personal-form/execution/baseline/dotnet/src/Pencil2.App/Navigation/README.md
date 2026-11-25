# Navigation

## Overview

Provides page registration, navigation routing, role-based access control, dirty-page confirmation guards, stage/cycle switching calculations, and container-backed view-model activation (`Pencil2.App.Navigation`).

## Interface

- `[Navigation.cs:PageCycleScope]` — `public enum PageCycleScope` (`All`, `ActiveCycle`, `CarveOut`).
- `[Navigation.cs:PageDescriptor]` — `public sealed record PageDescriptor(string Id, string TitleKey, IReadOnlySet<string> Roles, PageCycleScope CycleScope)`.
- `[Navigation.cs:IPageAccessStore]` — `public interface IPageAccessStore` exposing `GetPageRolesAsync` and `GetAllAsync`.
- `[Navigation.cs:PageRegistry]` — `public sealed class PageRegistry` exposing `Pages`, `ResolveRole`, `NormalizePageId`, `CanAccess`, `CanAccessAsync`, `GetAllowedPages`, `InvalidateOverrideCache`, and `LoadOverridesAsync`.
- `[Navigation.cs:IPageActivation]` — `public interface IPageActivation` exposing `Task ActivateAsync(CancellationToken ct = default)`.
- `[Navigation.cs:INavigationTarget]` — `public interface INavigationTarget` exposing `NavigationParameter` and `SetNavigationParameter(object? parameter)`.
- `[Navigation.cs:IDirtyAware]` — `public interface IDirtyAware` exposing `bool IsDirty` and `string DirtyMessageKey`.
- `[Navigation.cs:INavigationService]` — `public interface INavigationService` exposing navigation state, `RegisterFactory`, `RegisterAlias`, `CanLeaveAsync`, `CanNavigateToAsync`, `NavigateAsync`, `RefreshAsync`, and `GoBackAsync`.
- `[Navigation.cs:NavigationService]` — `public sealed class NavigationService : INavigationService`.
- `[Navigation.cs:CycleOption]` — `public sealed record CycleOption(string CycleCode, string Label, bool IsSupported, bool IsSelected, bool IsDisabled)`.
- `[Navigation.cs:StageSwitcherState]` — `public enum StageSwitcherState` (`Hidden`, `OneSupported`, `Multiple`).
- `[Navigation.cs:StageSwitcher]` — `public static class StageSwitcher` exposing `PreviewSuffixKey` and `Build(...)`.
- `[PageRegistrations.cs:PageViewEntry]` — `public sealed record PageViewEntry(string PageId, Type ViewModelType, Type ViewType, IReadOnlyList<Type>? portTypes = null)` with `RequiredPorts`.
- `[PageRegistrations.cs:PageRegistrations]` — `public static class PageRegistrations` exposing `All`, `RegisterFactories`, `Find`, and `TryGetViewType`.
- `[PageViewModelFactory.cs:CycleCodeAttribute]` — `public sealed class CycleCodeAttribute : Attribute`.
- `[PageViewModelFactory.cs:PageViewModelFactory]` — `public static class PageViewModelFactory` exposing `Create` and `RequiresCycleCode`.

## Invariants

- `[Navigation.cs:PageRegistry.CanAccessAsync]` — Grants unconditional access to `developer` and `admin` roles; checks effective roles (database overrides or default permissions) for all other roles.
- `[Navigation.cs:NavigationService.CanLeaveAsync]` / `[Navigation.cs:NavigationService.CanNavigateToAsync]` — Prompts user confirmation via `TimetableExitDialogHelper.ConfirmExitWithDialogAsync` when `ITimetableWorkspaceSession.IsDirty == true` (unless moving between internal timetable destinations in `CanNavigateToAsync`) or `IMessageService.ConfirmAsync` when `CurrentViewModel` is `IDirtyAware` with `IsDirty == true`.
- `[Navigation.cs:NavigationService.NavigateCoreAsync]` — Resolves aliases, reuses `CurrentViewModel` in-place via `SetNavigationParameter` when targeting the current page without `forceRecreate`, otherwise constructs a new view-model, records `_previous` history, disposes the replaced view-model if `IDisposable`, and raises `Navigated`.
- `[PageViewModelFactory.cs:PageViewModelFactory.Create]` — Enforces constructor parameter injection of active cycle code (`AppSession.ActiveCycle`) when marked with `[CycleCode]` or named `cycleCode`.

## Side Effects

- `[Navigation.cs:NavigationService.NavigateCoreAsync]` — Fires the `Navigated` event and disposes replaced view-model instances.
- `[Navigation.cs:PageRegistry.LoadOverridesAsync]` — Updates internal memory cache of page role overrides from `IPageAccessStore`.

## Verification

- Run: `dotnet test dotnet/tests/Pencil2.App.Tests/Pencil2.App.Tests.csproj`
