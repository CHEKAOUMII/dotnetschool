# Navigation

## Overview

Provides page registration, navigation routing, role-based access control, dirty-page confirmation guards, stage/cycle switching calculations, and container-backed view-model activation (`Pencil2.App.Navigation`).

## Interface

- `[Navigation.cs:PageCycleScope]` — `public enum PageCycleScope` (`All`, `ActiveCycle`, `CarveOut`).
- `[Navigation.cs:PageDescriptor]` — `public sealed record PageDescriptor(string Id, string TitleKey, IReadOnlySet<string> Roles, PageCycleScope CycleScope)`.
- `[Navigation.cs:IPageAccessStore]` — `public interface IPageAccessStore` exposing `GetPageRolesAsync` and `GetAllAsync`.
- `[Navigation.cs:PageRegistry]` — `public sealed class PageRegistry` exposing `Pages`, `ResolveRole`, trimmed `NormalizePageId`, single-role and multi-role `CanAccess`, `CanAccessAsync`, `GetAllowedPages`, `InvalidateOverrideCache`, and `LoadOverridesAsync`.
- `[Navigation.cs:IPageActivation]` — `public interface IPageActivation` exposing `Task ActivateAsync(CancellationToken ct = default)`.
- `[Navigation.cs:INavigationTarget]` — `public interface INavigationTarget` exposing `NavigationParameter` and `SetNavigationParameter(object? parameter)`.
- `[Navigation.cs:IDirtyAware]` — `public interface IDirtyAware` exposing `bool IsDirty` and `string DirtyMessageKey`.
- `[Navigation.cs:NavigationLeaveDecision]` — `public enum NavigationLeaveDecision` (`Continue`, `Allow`, `Block`).
- `[Navigation.cs:NavigationLeaveContext]` — `public sealed record NavigationLeaveContext(...)` carrying the current page/view-model plus requested and resolved destinations.
- `[Navigation.cs:INavigationLeaveGuard]` — `public interface INavigationLeaveGuard` exposing `EvaluateAsync`.
- `[Navigation.cs:INavigationService]` — `public interface INavigationService` exposing navigation state, `RegisterFactory`, `RegisterAlias`, `CanLeaveAsync`, `CanNavigateToAsync`, `NavigateAsync`, `RefreshAsync`, and `GoBackAsync`.
- `[Navigation.cs:NavigationService]` — `public sealed class NavigationService : INavigationService`.
- `[Navigation.cs:CycleOption]` — `public sealed record CycleOption(string CycleCode, string Label, bool IsSupported, bool IsSelected, bool IsDisabled)`.
- `[Navigation.cs:StageSwitcherState]` — `public enum StageSwitcherState` (`Hidden`, `OneSupported`, `Multiple`).
- `[Navigation.cs:StageSwitcher]` — `public static class StageSwitcher` exposing `PreviewSuffixKey` and `Build(...)`.
- `[PageRegistrations.cs:PageViewEntry]` — `public sealed record PageViewEntry(string PageId, Type ViewModelType, Type ViewType, IReadOnlyList<Type>? portTypes = null)` with `RequiredPorts`.
- `[PageRegistrations.cs:PageRegistrations]` — `public static class PageRegistrations` exposing `All`, `RegisterFactories`, `Find`, `IsPageAvailable`, and `TryGetViewType`.
- `[PageViewModelFactory.cs:CycleCodeAttribute]` — `public sealed class CycleCodeAttribute : Attribute`.
- `[PageViewModelFactory.cs:PageViewModelFactory]` — `public static class PageViewModelFactory` exposing `Create` and `RequiresCycleCode`.

## Invariants

- `[Navigation.cs:PageRegistry.CanAccess]` / `[Navigation.cs:PageRegistry.CanAccessAsync]` — Grant unconditional access to `developer` and `admin`; check database overrides or default permissions for all other roles. `CanAccess(IReadOnlyCollection<string>, string)` admits any effective role, while `NormalizePageId` trims whitespace and removes a case-insensitive `.html` suffix.
- `[PageRegistrations.cs:PageRegistrations.IsPageAvailable]` — A page is available only when every `RequiredPorts` port reports an adapter through `IModuleAvailability`.
- `[Navigation.cs:NavigationService.NavigateCoreAsync]` — Is the single admission pipeline: blank/unauthenticated/role-denied requests fail closed, the requested alias ID is checked before alias resolution, the resolved target then passes target-role, required-port, and factory checks, and only then are workflow/default leave guards evaluated. Same-page `INavigationTarget` updates preserve the view-model; page changes preserve requested-ID history, raise `Navigated`, and dispose replaced `IDisposable` view-models.
- `[Navigation.cs:NavigationService.CanLeaveCoreAsync]` — Evaluates every registered `INavigationLeaveGuard`; `Block` cancels, `Allow` skips remaining fallback checks, and `Continue` eventually reaches the standard `IDirtyAware` confirmation. Workflow-specific dialogs therefore live outside `NavigationService`.
- `[Navigation.cs:NavigationService.GoBackAsync]` — Re-enters the checked `NavigateAsync` pipeline with the original requested page ID and parameter. A denied or cancelled back transition leaves both the current page and history untouched.
- `[Navigation.cs:NavigationService.RefreshAsync]` — Re-enters access, availability, and factory checks with `forceRecreate: true` and the original requested alias, while skipping leave guards because the shell has already admitted the session-context switch.
- `[PageViewModelFactory.cs:PageViewModelFactory.Create]` — Enforces constructor parameter injection of active cycle code (`AppSession.ActiveCycle`) when marked with `[CycleCode]` or named `cycleCode`.

## Side Effects

- `[Navigation.cs:NavigationService.NavigateCoreAsync]` — Fires the `Navigated` event and disposes replaced view-model instances.
- `[Navigation.cs:PageRegistry.LoadOverridesAsync]` — Updates internal memory cache of page role overrides from `IPageAccessStore`.

## Verification

- Run: `dotnet test dotnet/tests/Pencil2.App.Tests/Pencil2.App.Tests.csproj`
