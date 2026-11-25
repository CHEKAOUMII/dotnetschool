# Checked Page Navigation Specification

- **Feature slug**: `checked-page-navigation`
- **Source review**: [Finding 1 in codebase-design-review-2026-11-22.md](../../docs/reviews/codebase-design-review-2026-11-22.md)
- **Domain vocabulary**: Canonical terms (`session school year`, `education cycle`, `timetable activity`) follow [GLOSSARY.md](../../GLOSSARY.md).
- **Status**: Draft specification, ready for implementation.

## Problem Statement

Page transitions in `Pencil2.App` currently enforce security, availability, and unsaved-work rules in two different places:

1. **Sidebar transitions** enter through `ShellViewModel.NavigateAsync` (`ShellViewModel.cs#L594-L624`), which checks role access (`PageRegistry.CanAccess`), required-adapter availability (`PageRegistrations.Find` + `IModuleAvailability`), and leave guards (`INavigationService.CanNavigateToAsync`) before calling `INavigationService.NavigateAsync`.
2. **In-page commands and Back** call `INavigationService.NavigateAsync` or `INavigationService.GoBackAsync` directly (`Navigation.cs#L322-L380`), bypassing role access and adapter-availability checks completely—and, for five callers, bypassing dirty-page prompts as well:
   - `ExamPaperTrackingViewModel.OpenExamCountSettingsAsync` (`ExamPaperTrackingViewModel.cs#L796`): viewers can open `exam-paper-tracking` and jump straight into `settings-defaults`, which is restricted to principals plus admin/developer bypass roles.
   - `StudentsListViewModel.OpenImportCenterAsync` (`StudentsListViewModel.cs#L650`), `TeachersViewModel.OpenImportCenterAsync` (`TeachersViewModel.cs#L675`), and `OrientationViewModel.OpenImportCenterAsync` (`OrientationViewModel.cs#L1031`): staff roles without `settings-imports` access can open the Import Center directly while skipping unsaved-work prompts.
   - `TimetableViewModel.OpenImportAsync` (`TimetableViewModel.cs#L559`): bypasses `PageRegistry.CanAccess` (including `page_role_access` DB overrides) and adapter-availability checks, and duplicates the leave-guard call manually.
   - `StudentProfileViewModel` `BackCommand` (`StudentProfileViewModel.cs#L160`): calls `GoBackAsync`, which checks leave guards but skips role access and availability checks.
   - `StudentCardViewModel` `OpenFullProfileCommand` (`StudentCardViewModel.cs#L41`): manually calls `CanLeaveAsync` before `NavigateAsync` and skips role/availability checks.

Additionally, `NavigationService` hardcodes a direct dependency on `ITimetableWorkspaceSession` and `TimetableExitDialogHelper` (`Navigation.cs#L5-L6,L256,L286-L309`), and `ShellViewModel` calls `DocumentPreview?.BeginClose()` twice on sidebar navigation (`ShellViewModel.cs#L617` and `#L628`).

## Goals & Non-Goals

### Goals
- Route every page transition—sidebar clicks, in-page navigation commands, Back (`GoBackAsync`), and context refreshes (`RefreshAsync`)—through one checked `INavigationService` implementation (`NavigationService`).
- Enforce role access from `IActorProvider` (single source of truth) on the **requested logical page ID before alias resolution**, and enforce target role access, required-adapter availability, and factory registration on the resolved target page ID before prompting any leave guard.
- Decouple timetable exit behavior from `NavigationService` behind a workflow leave-guard interface (`INavigationLeaveGuard`) while preserving the 3-button Save/Discard/Stay dialog for external exits and prompt-free hops between internal timetable pages.
- Remove duplicate pre-checks in `ShellViewModel`, `TimetableViewModel`, and `StudentCardViewModel` so dirty pages are prompted once (never twice) and `DocumentPreview?.BeginClose()` fires once per completed navigation.
- Preserve synchronous completion of `NavigateAsync` when no confirmation dialog is required (required by render-before-activation scheduling in `ShellViewModelTests`).

### Non-Goals
- Enforcing in-page tab permissions inside `TimetableViewModel.SwitchTabCommand` (tracked separately as an adjacent follow-up).
- Changing `SidebarMenu` visibility filtering or `ShellViewModel.Role` property semantics used by sidebar rendering and backup authorization.
- Modifying `OpenExamCountSettingsCommand.CanExecute` or hiding in-page shortcut buttons (the router itself enforces access and honors `page_role_access` database overrides uniformly).
- Modifying `TimetableWorkspaceSession.IsInternalDestination` or any `Pencil2.Application` / `Pencil2.Domain` / `Pencil2.Infrastructure` projects.

## Proposed Architecture

### Single Checked Navigation Pipeline

`NavigationService` (`Pencil2.App.Navigation`) becomes the sole owner of page-transition admission and leave enforcement. It receives five required singleton dependencies (`IMessageService`, `ILocalizer`, `PageRegistry`, `IModuleAvailability`, `IActorProvider`) and an optional collection of workflow leave guards (`IEnumerable<INavigationLeaveGuard>`). All six are singletons in `AppHostFactory` / `AppComposition`, satisfying `ValidateOnBuild = true` and `ValidateScopes = true`.

```text
Caller (ShellViewModel | in-page VM | GoBackAsync | RefreshAsync)
  └─▶ NavigationService.NavigateCoreAsync(pageId, parameter, forceRecreate, checkLeave, ct)
        1. Blank pageId? ──────────────────────────────────▶ Toast(Nav.AccessDenied) → false
        2. Normalize requestedId (Trim + strip .html + lower)
        3. Resolve active roles from IActorProvider
           (AuthorizationException or empty roles) ────────▶ Toast(Nav.AccessDenied) → false
        4. PageRegistry.CanAccess(roles, requestedId)? ────▶ false: Toast(Nav.AccessDenied) → false
        5. Resolve alias: requestedId → (targetId, targetParameter)
        6. targetId != requestedId and !CanAccess(targetId)? ▶ Toast(Nav.AccessDenied) → false
        7. PageRegistrations.IsPageAvailable(targetId, availability)
           AND factory registered for targetId? ───────────▶ false: Toast(Nav.PageUnavailable) → false
        8. !forceRecreate && CurrentPageId == targetId
           && CurrentViewModel is INavigationTarget? ──────▶ SetNavigationParameter(targetParameter),
                                                             update _currentRequestedPageId → true
        9. checkLeave == true?
           └─▶ CanLeaveCoreAsync(requestedId, targetId, ct)
                 a. Evaluate registered INavigationLeaveGuard instances:
                    - Block    → return false
                    - Allow    → skip default IDirtyAware check, proceed to step 10
                    - Continue → next guard, then default IDirtyAware check
                 b. CurrentViewModel is IDirtyAware { IsDirty: true }?
                    → ConfirmAsync(Nav.UnsavedTitle, DirtyMessageKey, Warning)
                    → declined: return false
       10. Create next VM from factory, apply INavigationTarget parameter,
           record _previous = (_currentRequestedPageId, previousParam) if page changed & !forceRecreate,
           update CurrentViewModel / CurrentPageId / _currentRequestedPageId,
           raise Navigated(this, targetId) [ShellViewModel.OnNavigated calls DocumentPreview?.BeginClose() once],
           dispose replaced previous VM if IDisposable → true
```

### Why Check Order Matters (Alias Security & Leave-Guard UX)

1. **Requested ID role check precedes alias resolution**: `PageRegistrations` aliases `timetable-teachers`, `timetable-students`, and `timetable-rooms` to `timetable` (`PageRegistrations.cs#L92-L94`). In `RoleCapabilities.cs#L130-L143`, `timetable` allows `Roles.Teacher`, whereas `timetable-teachers` and `timetable-rooms` exclude `Roles.Teacher`. Checking role access on `requestedId` first prevents `Roles.Teacher` from escalating into restricted alias pages and honors `page_role_access` overrides keyed on alias IDs. Checking `targetId` second prevents bypassing an override on the canonical page.
2. **Availability and factory checks precede leave guards**: A user with unsaved edits must not be asked to discard work for a page whose required port is unavailable or whose view-model factory is unregistered.
3. **First-run `setup` stays fail-closed**: Production startup launches `SetupWindow` directly in `App.StartSessionAsync` (`App.xaml.cs#L238-L245`) before login and before `ShellWindow` exists; `"setup"` is never navigated through `INavigationService`. Keeping `"setup"` absent from non-bypass role defaults prevents an authenticated viewer or staff member from opening first-run admin setup inside the shell.

### Workflow Leave-Guard Seam (`INavigationLeaveGuard`)

`TimetableViewModel` and `TimetableRedistributionViewModel` both implement `IDirtyAware` delegating to `_session.IsDirty` (`TimetableViewModel.cs#L243`, `TimetableRedistributionViewModel.cs#L226-L227`). A boolean-only leave guard would allow an internal hop (`timetable` ↔ `timetable-redistribution`) and then fall through to `NavigationService`'s `IDirtyAware` check, prompting a 2-button confirm dialog anyway.

Therefore `INavigationLeaveGuard.EvaluateAsync` returns a three-state `NavigationLeaveDecision`:
- `Continue`: This guard does not claim the transition (e.g., timetable session is clean, or user just saved/discarded the timetable and cleared `_session.IsDirty`); proceed to remaining guards and the default `IDirtyAware` check.
- `Allow`: This guard explicitly permits leaving while keeping workflow state dirty (internal timetable hop); skip remaining `IDirtyAware` fallback checks and proceed directly to navigation.
- `Block`: This guard refused leaving (user picked Stay or Save failed); abort immediately and return `false`.

`TimetableNavigationLeaveGuard` implements `INavigationLeaveGuard` in `Pencil2.App.Timetable`, removing all timetable imports and dependencies from `Navigation.cs`.

### Entry-Point Alignment (`RefreshAsync`, `GoBackAsync`, Callers)

- **`RefreshAsync`**: Calls `NavigateCoreAsync(_currentRequestedPageId ?? CurrentPageId, parameter, forceRecreate: true, checkLeave: false, ct)`. Because `ShellViewModel.SwitchDestinationAsync` already ran `CanLeaveAsync` before mutating the session school year or education cycle, `checkLeave: false` prevents double-prompting while still enforcing role access, availability, and factory lookup.
- **`GoBackAsync`**: Calls `NavigateAsync(previous.PageId, previous.Parameter, ct)` when `_previous` is present. Failed Back navigation (denied, unavailable, or declined leave guard) leaves `CurrentPageId`, `CurrentViewModel`, and `_previous` unchanged. Recording `_currentRequestedPageId` in `_previous` ensures Back re-validates the original logical alias ID when returning to an alias-opened page.
- **`ShellViewModel.NavigateAsync`**: Delegates directly to `_navigation.NavigateAsync(pageId ?? string.Empty, ct)`. `ShellViewModel.OnNavigated` remains the sole post-navigation `DocumentPreview?.BeginClose()` call site.
- **`TimetableViewModel.OpenImportAsync` & `StudentCardViewModel`**: Drop manual `CanNavigateToAsync` / `CanLeaveAsync` pre-checks so `NavigateAsync` prompts once. `StudentsListViewModel.ReturnToRosterAsync` (`StudentsListViewModel.cs#L525`) is not a router navigation (it closes an inline profile panel) and keeps its `CanLeaveAsync` call.

## Alternatives Considered

| Option | Summary | Trade-Offs & Disposition |
| --- | --- | --- |
| **A (Selected): Checked `INavigationService` + `INavigationLeaveGuard`** | Move role, availability, factory, and leave checks into `NavigationService`; extract timetable leave logic into `INavigationLeaveGuard`. | **Chosen.** Every existing and future caller already injects `INavigationService`, making bypasses structurally impossible. Keeps `Task<bool>` signatures intact and decouples `Navigation.cs` from `Timetable`. Cost: requires updating 22 direct `new NavigationService(...)` calls across 7 test files to pass required dependencies. |
| **B (Rejected): New `ICheckedNavigationService` facade over raw `INavigationService`** | Keep `NavigationService` unchecked and migrate callers to a shell-facing wrapper. | **Rejected.** Leaves an unchecked `INavigationService` registered in DI that any new view-model can accidentally inject, recreating the exact vulnerability class; adds a redundant abstraction. |
| **C (Rejected): Enforce access inside `PageViewModelFactory` / DI resolution** | Check `PageRegistry.CanAccess` when constructing a view-model. | **Rejected.** `PageViewModelFactory` receives only `Type` (`TimetableViewModel`), not the requested logical page/alias ID (`timetable-teachers` vs `timetable`), runs after dirty-page leave prompts, cannot gate in-place `INavigationTarget` parameter updates, and raises exceptions instead of clean warning toasts. |
| **D (Rejected): Optional nullable `PageRegistry`/`IActorProvider` constructor parameters on `NavigationService`** | Default missing security dependencies to `null` (skipping checks) to avoid touching existing unit test constructors. | **Rejected.** Creates a fail-open constructor footgun where tests or future compositions silently bypass authorization. Explicit required parameters fail closed at compile time and DI validation time. |

## Risks & Limits

- **Role synchronization in `ShellViewModel` tests vs. production**: In production (`App.xaml.cs#L125-L141`), `AppSession` (`IActorProvider`) is signed in once before `ShellViewModel` is constructed and supplies both `NavigationService`'s `IActorProvider` and `ShellViewModel`'s initial `Role`. There is no runtime user-switching UI today; if runtime re-login is added later, `ShellViewModel` should subscribe to `SessionContext.Changed` and read from `IActorProvider` directly.
- **Synchronous `PageRegistry.CanAccess` relies on startup cache**: `NavigationService` uses synchronous `PageRegistry.CanAccess` (preloaded by `PageRegistry.LoadOverridesAsync()` in `App.xaml.cs#L249`) so clean navigations complete synchronously on the UI thread without DB I/O. If a future admin screen edits `page_role_access` rows at runtime, it must call `LoadOverridesAsync()` after saving.
- **Concurrent navigation during modal confirmation**: `ShellViewModel.NavigateCommand` blocks concurrent sidebar clicks via `AsyncRelayCommand`, and WPF modal confirm/action dialogs block parent window input while open. Headless unit tests calling `NavigateAsync` concurrently on the same `NavigationService` instance are not serialized.
- **Synthetic test page IDs**: Existing unit tests register non-matrix page IDs (`"first"`, `"second"`, `"dirty"`, `"clean"`, `"target"`, `"previous"`, `"profile"`). These continue to pass when tests supply `TestActorProvider.Admin()` (bypass role) and `FakeModuleAvailability.AllAvailable()`. Non-admin tests strictly evaluate against `RoleCapabilities` + `page_role_access` overrides.
- **Existing test contract flip**: `NavigationGuardTests.NavigationNoLongerAsksAboutDirtyPages` (`NavigationGuardTests.cs#L143-L158`) explicitly asserts the old unchecked behavior (`NavigateAsync` skipping dirty prompts) and must be replaced with tests asserting the new checked behavior.

---

## Detailed Implementation Plan

### Target Scope & File Boundary

#### Create
- `dotnet/src/Pencil2.App/Timetable/TimetableNavigationLeaveGuard.cs`

#### Modify — Production
- `dotnet/src/Pencil2.App/Navigation/Navigation.cs`
- `dotnet/src/Pencil2.App/Navigation/PageRegistrations.cs`
- `dotnet/src/Pencil2.App/Shell/ShellViewModel.cs`
- `dotnet/src/Pencil2.App/Services/AppComposition.cs`
- `dotnet/src/Pencil2.App/Timetable/TimetableViewModel.cs`
- `dotnet/src/Pencil2.App/Students/StudentCardViewModel.cs`

#### Modify — Documentation
- `dotnet/src/Pencil2.App/Navigation/README.md`
- `dotnet/src/Pencil2.App/Timetable/README.md`

#### Modify — Tests
- `dotnet/tests/Pencil2.App.Tests/TestActorProvider.cs`
- `dotnet/tests/Pencil2.App.Tests/Navigation/NavigationGuardTests.cs`
- `dotnet/tests/Pencil2.App.Tests/Navigation/NavigationContextRefreshTests.cs`
- `dotnet/tests/Pencil2.App.Tests/Timetable/TimetableExitDialogHelperTests.cs`
- `dotnet/tests/Pencil2.App.Tests/Grades/ExamPaperTrackingViewModelTests.cs`
- `dotnet/tests/Pencil2.App.Tests/ShellViewModelTests.cs`
- `dotnet/tests/Pencil2.App.Tests/SidebarTests.cs`
- `dotnet/tests/Pencil2.App.Tests/Shell/ShutdownCoordinatorTests.cs`
- `dotnet/tests/Pencil2.App.Tests/Teachers/TeachersViewModelListTests.cs`
- `dotnet/tests/Pencil2.App.Tests/Students/StudentCardViewModelTests.cs`
- `dotnet/tests/Pencil2.App.Tests/Students/StudentsListViewModelTests.cs`
- `dotnet/tests/Pencil2.App.Tests/CompositionTests.cs`

#### Delete
- None.

---

### Phase 1: Leave-Guard Seam, Checked `NavigationService`, and DI Wiring

#### Step 1.1 — `dotnet/src/Pencil2.App/Navigation/PageRegistrations.cs`
1. Add `using Pencil2.App.Services;`.
2. Add static availability helper on `PageRegistrations` (after `Find`):
   ```csharp
   /// <summary>D-RF1: a page is available only when every required port has an adapter.</summary>
   public static bool IsPageAvailable(string pageId, IModuleAvailability availability)
   {
       ArgumentNullException.ThrowIfNull(availability);
       PageViewEntry? entry = Find(pageId);
       return entry is null || entry.RequiredPorts.All(availability.IsAvailable);
   }
   ```

#### Step 1.2 — `dotnet/src/Pencil2.App/Navigation/Navigation.cs`
1. Remove `using Pencil2.Application.Timetable;` and `using Pencil2.App.Timetable;`.
2. Update `PageRegistry.NormalizePageId(string pageId)`:
   ```csharp
   public static string NormalizePageId(string pageId)
   {
       string trimmed = pageId.Trim();
       return trimmed.EndsWith(".html", StringComparison.OrdinalIgnoreCase)
           ? trimmed[..^5].ToLowerInvariant()
           : trimmed.ToLowerInvariant();
   }
   ```
3. Add multi-role overload on `PageRegistry` immediately after `CanAccess(string role, string pageId)`:
   ```csharp
   public bool CanAccess(IReadOnlyCollection<string> roles, string pageId)
   {
       ArgumentNullException.ThrowIfNull(roles);
       foreach (string role in roles)
       {
           if (CanAccess(role, pageId))
           {
               return true;
           }
       }

       return false;
   }
   ```
4. Add leave-guard types in `Pencil2.App.Navigation` (immediately after `IDirtyAware`):
   ```csharp
   /// <summary>Result of evaluating a workflow-specific navigation leave guard.</summary>
   public enum NavigationLeaveDecision
   {
       /// <summary>Guard does not claim this transition; continue to remaining guards and IDirtyAware.</summary>
       Continue,
       /// <summary>Guard explicitly permits leaving without running the default IDirtyAware prompt.</summary>
       Allow,
       /// <summary>Guard blocked leaving; cancel the navigation or context switch.</summary>
       Block,
   }

   /// <summary>Transition details supplied to <see cref="INavigationLeaveGuard"/>.</summary>
   public sealed record NavigationLeaveContext(
       string? CurrentPageId,
       object? CurrentViewModel,
       string? DestinationPageId,
       string? ResolvedDestinationPageId);

   /// <summary>Workflow leave guard consulted before leaving a page, switching session context, or closing.</summary>
   public interface INavigationLeaveGuard
   {
       Task<NavigationLeaveDecision> EvaluateAsync(NavigationLeaveContext context, CancellationToken ct = default);
   }
   ```
5. Update `NavigationService`:
   - Fields:
     - `private readonly Services.IMessageService _messages;`
     - `private readonly Services.ILocalizer _localizer;`
     - `private readonly PageRegistry _registry;`
     - `private readonly Services.IModuleAvailability _availability;`
     - `private readonly IActorProvider _actorProvider;`
     - `private readonly IReadOnlyList<INavigationLeaveGuard> _leaveGuards;`
     - `private readonly Dictionary<string, Func<object>> _factories = new(StringComparer.OrdinalIgnoreCase);`
     - `private readonly Dictionary<string, (string TargetId, object? Parameter)> _aliases = new(StringComparer.OrdinalIgnoreCase);`
     - `private string? _currentRequestedPageId;`
     - `private (string PageId, object? Parameter)? _previous;`
   - Constructor:
     ```csharp
     public NavigationService(
         Services.IMessageService messages,
         Services.ILocalizer localizer,
         PageRegistry registry,
         Services.IModuleAvailability availability,
         IActorProvider actorProvider,
         IEnumerable<INavigationLeaveGuard>? leaveGuards = null)
     {
         _messages = messages ?? throw new ArgumentNullException(nameof(messages));
         _localizer = localizer ?? throw new ArgumentNullException(nameof(localizer));
         _registry = registry ?? throw new ArgumentNullException(nameof(registry));
         _availability = availability ?? throw new ArgumentNullException(nameof(availability));
         _actorProvider = actorProvider ?? throw new ArgumentNullException(nameof(actorProvider));
         _leaveGuards = leaveGuards?.ToArray() ?? [];
     }
     ```
   - `CanLeaveAsync(CancellationToken ct = default)` → `CanLeaveCoreAsync(destinationPageId: null, resolvedDestinationPageId: null, ct)`.
   - `CanNavigateToAsync(string pageId, CancellationToken ct = default)`:
     - If `string.IsNullOrWhiteSpace(pageId)`, delegate to `CanLeaveAsync(ct)`.
     - Otherwise normalize `requestedId = PageRegistry.NormalizePageId(pageId)`, resolve alias `(targetId, _)`, and call `CanLeaveCoreAsync(requestedId, targetId, ct)`.
   - `CanLeaveCoreAsync(string? destinationPageId, string? resolvedDestinationPageId, CancellationToken ct)`:
     ```csharp
     private async Task<bool> CanLeaveCoreAsync(
         string? destinationPageId,
         string? resolvedDestinationPageId,
         CancellationToken ct)
     {
         var context = new NavigationLeaveContext(
             CurrentPageId,
             CurrentViewModel,
             destinationPageId,
             resolvedDestinationPageId);
         foreach (INavigationLeaveGuard guard in _leaveGuards)
         {
             NavigationLeaveDecision decision = await guard.EvaluateAsync(context, ct).ConfigureAwait(true);
             if (decision == NavigationLeaveDecision.Block)
             {
                 return false;
             }

             if (decision == NavigationLeaveDecision.Allow)
             {
                 return true;
             }
         }

         if (CurrentViewModel is IDirtyAware dirty && dirty.IsDirty)
         {
             var answer = await _messages.ConfirmAsync(new Services.ConfirmRequest(
                 _localizer.GetString("Nav.UnsavedTitle"),
                 _localizer.GetString(dirty.DirtyMessageKey),
                 Services.ConfirmType.Warning), ct).ConfigureAwait(true);
             return answer.Confirmed;
         }

         return true;
     }
     ```
   - `RefreshAsync(CancellationToken ct = default)`:
     ```csharp
     public Task<bool> RefreshAsync(CancellationToken ct = default)
     {
         if (CurrentPageId is null)
         {
             return Task.FromResult(false);
         }

         string pageId = _currentRequestedPageId ?? CurrentPageId;
         object? parameter = (CurrentViewModel as INavigationTarget)?.NavigationParameter;
         return NavigateCoreAsync(pageId, parameter, forceRecreate: true, checkLeave: false, ct);
     }
     ```
   - `NavigateAsync(string pageId, CancellationToken ct = default)` → `NavigateAsync(pageId, null, ct)`.
   - `NavigateAsync(string pageId, object? parameter, CancellationToken ct = default)` → `NavigateCoreAsync(pageId, parameter, forceRecreate: false, checkLeave: true, ct)`.
   - `GoBackAsync(CancellationToken ct = default)`:
     ```csharp
     public Task<bool> GoBackAsync(CancellationToken ct = default)
     {
         if (_previous is not { } previous)
         {
             return Task.FromResult(false);
         }

         return NavigateAsync(previous.PageId, previous.Parameter, ct);
     }
     ```
   - `TryGetActiveRoles(out IReadOnlyCollection<string> roles)`:
     ```csharp
     private bool TryGetActiveRoles(out IReadOnlyCollection<string> roles)
     {
         try
         {
             IReadOnlySet<string> actorRoles = _actorProvider.Current.Roles;
             if (actorRoles.Count > 0)
             {
                 roles = actorRoles;
                 return true;
             }
         }
         catch (AuthorizationException)
         {
             // Unauthenticated actor: fail closed.
         }

         roles = [];
         return false;
     }
     ```
   - `NavigateCoreAsync(string pageId, object? parameter, bool forceRecreate, bool checkLeave, CancellationToken ct)`:
     ```csharp
     private async Task<bool> NavigateCoreAsync(
         string pageId,
         object? parameter,
         bool forceRecreate,
         bool checkLeave,
         CancellationToken ct)
     {
         if (string.IsNullOrWhiteSpace(pageId))
         {
             _messages.Toast(_localizer.GetString("Nav.AccessDenied"), Services.MessageSeverity.Warning);
             return false;
         }

         string requestedId = PageRegistry.NormalizePageId(pageId);
         if (!TryGetActiveRoles(out IReadOnlyCollection<string> roles)
             || !_registry.CanAccess(roles, requestedId))
         {
             _messages.Toast(_localizer.GetString("Nav.AccessDenied"), Services.MessageSeverity.Warning);
             return false;
         }

         string targetId = requestedId;
         object? targetParameter = parameter;
         if (_aliases.TryGetValue(requestedId, out var alias))
         {
             targetId = alias.TargetId;
             targetParameter ??= alias.Parameter;
         }

         if (!string.Equals(targetId, requestedId, StringComparison.OrdinalIgnoreCase)
             && !_registry.CanAccess(roles, targetId))
         {
             _messages.Toast(_localizer.GetString("Nav.AccessDenied"), Services.MessageSeverity.Warning);
             return false;
         }

         if (!PageRegistrations.IsPageAvailable(targetId, _availability)
             || !_factories.TryGetValue(targetId, out var factory))
         {
             _messages.Toast(_localizer.GetString("Nav.PageUnavailable"), Services.MessageSeverity.Warning);
             return false;
         }

         if (!forceRecreate
             && CurrentPageId is not null
             && string.Equals(CurrentPageId, targetId, StringComparison.OrdinalIgnoreCase)
             && CurrentViewModel is INavigationTarget currentTarget)
         {
             currentTarget.SetNavigationParameter(targetParameter);
             _currentRequestedPageId = requestedId;
             return true;
         }

         if (checkLeave && !await CanLeaveCoreAsync(requestedId, targetId, ct).ConfigureAwait(true))
         {
             return false;
         }

         object? previous = CurrentViewModel;
         object next = factory();
         if (next is INavigationTarget target)
         {
             target.SetNavigationParameter(targetParameter);
         }

         if (!forceRecreate
             && CurrentPageId is not null
             && !string.Equals(CurrentPageId, targetId, StringComparison.OrdinalIgnoreCase))
         {
             _previous = (_currentRequestedPageId ?? CurrentPageId, (previous as INavigationTarget)?.NavigationParameter);
         }

         CurrentViewModel = next;
         CurrentPageId = targetId;
         _currentRequestedPageId = requestedId;
         Navigated?.Invoke(this, targetId);

         if (previous is IDisposable disposable && !ReferenceEquals(previous, CurrentViewModel))
         {
             disposable.Dispose();
         }

         return true;
     }
     ```

#### Step 1.3 — Create `dotnet/src/Pencil2.App/Timetable/TimetableNavigationLeaveGuard.cs`
Create `TimetableNavigationLeaveGuard` implementing `INavigationLeaveGuard`:
```csharp
using Pencil2.App.Navigation;
using Pencil2.App.Services;
using Pencil2.Application.Timetable;

namespace Pencil2.App.Timetable;

/// <summary>
/// Timetable workflow leave guard: keeps internal hops between timetable pages
/// prompt-free while showing the Save / Discard / Stay dialog on external exits,
/// session switches, or window close.
/// </summary>
public sealed class TimetableNavigationLeaveGuard : INavigationLeaveGuard
{
    private readonly ITimetableWorkspaceSession _session;
    private readonly IMessageService _messages;
    private readonly ILocalizer _localizer;

    public TimetableNavigationLeaveGuard(
        ITimetableWorkspaceSession session,
        IMessageService messages,
        ILocalizer localizer)
    {
        _session = session ?? throw new ArgumentNullException(nameof(session));
        _messages = messages ?? throw new ArgumentNullException(nameof(messages));
        _localizer = localizer ?? throw new ArgumentNullException(nameof(localizer));
    }

    public Task<NavigationLeaveDecision> EvaluateAsync(
        NavigationLeaveContext context,
        CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(context);
        if (!_session.IsDirty)
        {
            return Task.FromResult(NavigationLeaveDecision.Continue);
        }

        if (context.DestinationPageId is not null
            && _session.IsInternalDestination(context.CurrentPageId)
            && (_session.IsInternalDestination(context.DestinationPageId)
                || _session.IsInternalDestination(context.ResolvedDestinationPageId)))
        {
            return Task.FromResult(NavigationLeaveDecision.Allow);
        }

        return PromptExitAsync(ct);
    }

    private async Task<NavigationLeaveDecision> PromptExitAsync(CancellationToken ct)
    {
        bool canExit = await TimetableExitDialogHelper
            .ConfirmExitWithDialogAsync(_session, _messages, _localizer, ct)
            .ConfigureAwait(true);
        return canExit ? NavigationLeaveDecision.Continue : NavigationLeaveDecision.Block;
    }
}
```
Notice the fast paths (`!_session.IsDirty` and internal destination hops) return `Task.FromResult(...)` synchronously without allocating an async state machine, preserving synchronous completion of clean `NavigateAsync` calls.

#### Step 1.4 — `dotnet/src/Pencil2.App/Services/AppComposition.cs`
Immediately after `services.AddSingleton<ITimetableWorkspaceSession, TimetableWorkspaceSession>();` (line 276), add:
```csharp
services.AddSingleton<INavigationLeaveGuard, TimetableNavigationLeaveGuard>();
```
Verify `AppHostFactory.cs#L129` (`services.AddSingleton<Navigation.INavigationService, Navigation.NavigationService>();`) remains unchanged and resolves all 6 singleton constructor dependencies cleanly.

#### Phase 1 Checkpoint
- Build `Pencil2.App` (`dotnet build dotnet/src/Pencil2.App/Pencil2.App.csproj`) — must succeed with 0 errors and 0 warnings.

---

### Phase 2: Caller Cleanup (Eliminate Duplicate Checks, Double-Prompts, and Duplicate Preview Close)

#### Step 2.1 — `dotnet/src/Pencil2.App/Shell/ShellViewModel.cs`
1. Replace `NavigateAsync(string? pageId, CancellationToken ct = default)` (`#L594-L624`) with:
   ```csharp
   private Task NavigateAsync(string? pageId, CancellationToken ct = default) =>
       _navigation.NavigateAsync(pageId ?? string.Empty, ct);
   ```
   `OnNavigated` (`#L626-L641`) keeps the sole post-navigation `DocumentPreview?.BeginClose()` call.
2. Simplify `IsPageAvailable(string pageId)` (`#L709-L713`) to:
   ```csharp
   private bool IsPageAvailable(string pageId) =>
       PageRegistrations.IsPageAvailable(pageId, _availability);
   ```

#### Step 2.2 — `dotnet/src/Pencil2.App/Timetable/TimetableViewModel.cs`
Replace `OpenImportAsync` (`#L559-L565`) with:
```csharp
private async Task OpenImportAsync(CancellationToken ct)
{
    if (_navigation is not null)
    {
        await _navigation.NavigateAsync("settings-imports", ct).ConfigureAwait(true);
    }
}
```

#### Step 2.3 — `dotnet/src/Pencil2.App/Students/StudentCardViewModel.cs`
Replace lines `#L41-L45` inside `_openFullProfileCommand` with:
```csharp
if (navigation is not null
    && !await navigation.NavigateAsync("student-profile-prototype", new StudentProfileRequest(Card.Student.Code), ct).ConfigureAwait(true))
{
    return;
}
```

#### Phase 2 Checkpoint
- Build `Pencil2.App` (`dotnet build dotnet/src/Pencil2.App/Pencil2.App.csproj`) — must succeed with 0 errors.

---

### Phase 3: Update Existing Tests & Add Regression Suite

#### Step 3.1 — `dotnet/tests/Pencil2.App.Tests/TestActorProvider.cs`
Add two static factories on `TestActorProvider` (plus an unauthenticated test double):
```csharp
public static TestActorProvider ForRole(string role, string cycleCode = CycleCodes.Collegial) =>
    new(new ActorContext(3, cycleCode, new HashSet<string>(StringComparer.OrdinalIgnoreCase) { role }));

public static IActorProvider Unauthenticated() => new UnauthenticatedActorProvider();

private sealed class UnauthenticatedActorProvider : IActorProvider
{
    public ActorContext Current =>
        throw new AuthorizationException(AuthorizationErrorCodes.AuthRequired, string.Empty);
}
```

#### Step 3.2 — Update Existing `NavigationService` Constructor Calls (22 call sites across 7 files)
Update every existing direct instantiation of `NavigationService` to pass `(messages, localizer, registry, availability, actorProvider[, leaveGuards])`:
1. `dotnet/tests/Pencil2.App.Tests/Navigation/NavigationGuardTests.cs` (`#L95, #L118, #L147, #L165`): pass `new PageRegistry(), FakeModuleAvailability.AllAvailable(), TestActorProvider.Admin()`.
2. `dotnet/tests/Pencil2.App.Tests/Navigation/NavigationContextRefreshTests.cs` (`#L49, #L71, #L98`): pass `new PageRegistry(), FakeModuleAvailability.AllAvailable(), TestActorProvider.Admin()`.
3. `dotnet/tests/Pencil2.App.Tests/Timetable/TimetableExitDialogHelperTests.cs` (`#L124, #L144`): pass `new PageRegistry(), FakeModuleAvailability.AllAvailable(), TestActorProvider.Admin(), [new TimetableNavigationLeaveGuard(session, messages, localizer)]`.
4. `dotnet/tests/Pencil2.App.Tests/ShellViewModelTests.cs`:
   - `#L486` (`NewDirtyShellAsync`): pass `registry, FakeModuleAvailability.AllAvailable(), session` (sharing the `PageRegistry` passed to `NewShell`).
   - `#L664, #L690, #L720, #L740, #L1132`: pass `registry, FakeModuleAvailability.AllAvailable(), TestActorProvider.Admin()`.
   - Update `TrackingNavigationService` (`#L128-L173`):
     - In `NavigateAsync(string pageId, CancellationToken ct)`: call `if (!await CanLeaveAsync(ct)) return false;` before invoking `_navigate` / setting `CurrentPageId` / raising `Navigated`.
     - Add `RefreshAsync(CancellationToken ct = default)` override calling an internal `NavigateUncheckedAsync(CurrentPageId, (CurrentViewModel as INavigationTarget)?.NavigationParameter, ct)` so `SwitchDestinationAsync` does not double-count `CanLeaveCalls`.
   - Update `PreviewPresentation` (`#L35-L45`) with `public int BeginCloseCalls { get; private set; }` incremented in `BeginClose()`, and assert `Assert.Equal(allowLeaving ? 1 : 0, preview.BeginCloseCalls);` in `SidebarNavigationClosesPreviewOnlyAfterDirtyPageAllowsLeaving` (`#L69-L81`) to pin that `BeginClose()` is no longer called twice.
5. `dotnet/tests/Pencil2.App.Tests/SidebarTests.cs` (`#L20, #L134, #L156`): share the same `PageRegistry` and `IModuleAvailability` instance between `NavigationService` and `ShellViewModel`, passing `TestActorProvider.ForRole(role)`.
6. `dotnet/tests/Pencil2.App.Tests/Shell/ShutdownCoordinatorTests.cs` (`#L382, #L450, #L559`): pass `new PageRegistry(), FakeModuleAvailability.AllAvailable(), TestActorProvider.Admin()` (on `#L559`, pass `FakeModuleAvailability.UnavailablePagePorts()` matching `ShellViewModel`).
7. `dotnet/tests/Pencil2.App.Tests/Teachers/TeachersViewModelListTests.cs` (`#L569`): pass `new PageRegistry(), FakeModuleAvailability.AllAvailable(), TestActorProvider.Admin()`.

#### Step 3.3 — Test Plan (New & Updated Regression Tests)

| Test File | Test Method | Setup & Exact Assertions |
| --- | --- | --- |
| `Navigation/NavigationGuardTests.cs` | `NavigateAsyncEnforcesDirtyLeaveGuardAndStaysOnDecline` *(replaces `NavigationNoLongerAsksAboutDirtyPages`)* | Dirty page mounted on `NavigationService`. With `ConfirmAnswer = false`, `NavigateAsync("clean")` returns `false`, `CurrentPageId == "dirty"`, `CurrentViewModel == dirty`, `ConfirmCalls == 1`, `"clean"` factory not called. With `ConfirmAnswer = true`, returns `true`, `CurrentPageId == "clean"`, `ConfirmCalls == 2`. |
| `Navigation/NavigationGuardTests.cs` | `NavigateAsyncChecksRequestedAliasBeforeResolvingToTimetable` | Register `PageRegistrations.RegisterFactories` with counting factory for `timetable`. As `TestActorProvider.ForRole(Roles.Teacher)`: `NavigateAsync("timetable-teachers")` and `NavigateAsync("timetable-rooms")` return `false`, raise `Nav.AccessDenied` warning toast, factory call count `0`; `NavigateAsync("timetable-students")` returns `true`, factory called once with parameter `"students"`. As `TestActorProvider.ForRole(Roles.Principal)`: `NavigateAsync("timetable-teachers")` returns `true` with parameter `"teachers"`. |
| `Navigation/NavigationGuardTests.cs` | `NavigateAsyncEnforcesPageRoleOverrideOnAliasAndCanonicalTarget` | `PageRegistry` with `IPageAccessStore` override setting `timetable` → `[]` denies `Roles.Teacher` on `"timetable-students"` (`Nav.AccessDenied`, factory count `0`). Override granting `timetable-teachers` → `[Roles.Teacher]` while keeping `timetable` default allows `Roles.Teacher` on `"timetable-teachers"`. |
| `Navigation/NavigationGuardTests.cs` | `NavigateAsyncDeniesUnauthenticatedActorAndSetupForNonBypassRoles` | `TestActorProvider.Unauthenticated()` navigating to `"index"` returns `false` with `Nav.AccessDenied`. `TestActorProvider.ForRole(Roles.Viewer)` and `Roles.Principal` navigating to `"setup"` return `false` with `Nav.AccessDenied` and factory count `0`. |
| `Navigation/NavigationGuardTests.cs` | `UnavailableOrUnregisteredPageFailsBeforeDirtyPrompt` | Dirty page mounted; `FakeModuleAvailability.UnavailablePagePorts()`. `NavigateAsync("exams-schedule")` and `NavigateAsync("exams-tests")` return `false`, raise `Nav.PageUnavailable` warning toast, `ConfirmCalls == 0`, current page unchanged. |
| `Navigation/NavigationGuardTests.cs` | `GoBackAsyncRechecksAccessIncludingOriginalAliasAndPreservesHistoryOnDenial` | Principal navigates `"timetable-teachers"` → `"index"` (dirty). Override revokes `"timetable-teachers"` for principal (`LoadOverridesAsync`). `GoBackAsync()` returns `false`, raises `Nav.AccessDenied`, `ConfirmCalls == 0`, `CurrentPageId == "index"`, `CanGoBack == true`. |
| `Navigation/NavigationGuardTests.cs` | `SamePageNavigationChecksAliasAccessBeforeUpdatingParameterAndSkipsLeavePromptWhenAllowed` | `TargetPage : INavigationTarget, IDirtyAware { IsDirty = true }` mounted at `"timetable"`. As `Roles.Teacher`: `NavigateAsync("timetable-teachers")` returns `false` (`Nav.AccessDenied`), `NavigationParameter` unchanged. As `Roles.Principal`: `NavigateAsync("timetable-teachers")` returns `true`, `NavigationParameter == "teachers"`, `ConfirmCalls == 0`. |
| `Navigation/NavigationGuardTests.cs` | `RefreshAsyncSkipsLeaveGuardWhileEnforcingAccessAndAvailability` | Dirty page mounted at `"students-list"` as `Roles.Viewer`. `RefreshAsync()` recreates VM with `ConfirmCalls == 0`. After DB override revokes `"students-list"`, `RefreshAsync()` returns `false`, raises `Nav.AccessDenied`, keeps previous VM. |
| `Grades/ExamPaperTrackingViewModelTests.cs` | `OpenExamCountSettingsDeniedForViewerAndAllowedForPrincipalWithRealRouter` | Wire real `NavigationService` with `PageRegistry`, `FakeModuleAvailability.AllAvailable()`, and `TestActorProvider.ForRole(Roles.Viewer)` + counting factory for `"settings-defaults"`. Navigate to `"exam-paper-tracking"`, execute `vm.OpenExamCountSettingsCommand.ExecuteAsync(null)`. Assert `CurrentPageId == "exam-paper-tracking"`, settings factory count `0`, `Nav.AccessDenied` warning toast raised. Repeat with `Roles.Principal`: assert `CurrentPageId == "settings-defaults"`, factory count `1`. |
| `Timetable/TimetableExitDialogHelperTests.cs` | `TimetableNavigationLeaveGuardAllowsInternalHopAndPromptsOnceOnExternalNavigate` | Wire real `NavigationService` with `TimetableNavigationLeaveGuard`, dirty `TimetableWorkspaceSession`, and a dirty `IDirtyAware` timetable VM stub (`IsDirty => session.IsDirty`). Assert `NavigateAsync("timetable-redistribution")` returns `true` with `ActionCalls == 0` and `ConfirmCalls == 0` (proving `Allow` suppresses `IDirtyAware` fallback). Then assert `NavigateAsync("settings-imports")` prompts `ActionAsync` exactly once (`Stay` → returns `false`, stays on `timetable-redistribution`; `Discard` → returns `true`, `CurrentPageId == "settings-imports"`, `ConfirmCalls == 0`). |
| `Teachers/TeachersViewModelListTests.cs` | `ImportShortcutDeniedForViewerAndPromptsWhenDirtyWithRealRouter` | Real `NavigationService` as `Roles.Viewer`: `vm.OpenImportCenterAsync()` keeps current page, raises `Nav.AccessDenied`, does not construct `settings-imports`. As `Roles.Principal` with dirty `TeachersViewModel`: declined confirm keeps current page (`ConfirmCalls == 1`); confirmed navigates to `"settings-imports"` (`ConfirmCalls == 2`). |
| `Students/StudentsListViewModelTests.cs` | `OpenImportCenterDeniedForViewerAndRespectsDirtyStateWithRealRouter` | Real `NavigationService` as `Roles.Viewer`: `OpenImportCenterAsync()` raises `Nav.AccessDenied` and never constructs `settings-imports`. As `Roles.Principal` with dirty `StudentsListViewModel`: declined confirm blocks navigation (`ConfirmCalls == 1`). |
| `Students/StudentCardViewModelTests.cs` | `OpenFullProfilePromptsDirtyPageOnceAndCancelsWithoutEvent` | Real `NavigationService` with dirty current page and `ConfirmAnswer = false`: executing `OpenFullProfileCommand` prompts once (`ConfirmCalls == 1`), does not navigate, and does not raise `FullProfileRequested`. With `ConfirmAnswer = true`, navigates once (`ConfirmCalls == 2`) and raises `FullProfileRequested`. |
| `CompositionTests.cs` | `NavigationServiceResolvesWithTimetableLeaveGuardFromProductionHost` | Using `TestHost`: resolve `INavigationService` (assert `NavigationService`) and `IEnumerable<INavigationLeaveGuard>` (assert contains `TimetableNavigationLeaveGuard`). |

#### Phase 3 Checkpoint
Run focused tests first, then full `Pencil2.App.Tests`:
```powershell
dotnet test dotnet/tests/Pencil2.App.Tests/Pencil2.App.Tests.csproj --filter "FullyQualifiedName~Navigation|FullyQualifiedName~ShellViewModelTests|FullyQualifiedName~SidebarTests|FullyQualifiedName~ShutdownCoordinatorTests|FullyQualifiedName~TimetableExitDialogHelperTests|FullyQualifiedName~ExamPaperTrackingViewModelTests|FullyQualifiedName~TeachersViewModelListTests|FullyQualifiedName~StudentCardViewModelTests|FullyQualifiedName~StudentsListViewModelTests|FullyQualifiedName~CompositionTests|FullyQualifiedName~ModuleAvailabilityDriftTests"
dotnet test dotnet/tests/Pencil2.App.Tests/Pencil2.App.Tests.csproj
```
All tests must pass with 0 failures and 0 build warnings.

---

### Phase 4: Directory Documentation Sync & Final Verification

#### Step 4.1 — `dotnet/src/Pencil2.App/Navigation/README.md`
Update the **Interface** and **Invariants** sections to document:
- `PageRegistry.CanAccess(IReadOnlyCollection<string>, string)` and trimmed `NormalizePageId`.
- `PageRegistrations.IsPageAvailable(string, IModuleAvailability)`.
- `NavigationLeaveDecision`, `NavigationLeaveContext`, and `INavigationLeaveGuard`.
- `NavigationService`'s checked pipeline (requested-ID role check before alias resolution, target role/availability/factory check before leave guards, single-prompt `GoBackAsync`, skip-leave `RefreshAsync`, fail-closed unauthenticated handling).

#### Step 4.2 — `dotnet/src/Pencil2.App/Timetable/README.md`
Add `[TimetableNavigationLeaveGuard.cs:TimetableNavigationLeaveGuard]` under **Interface** and note its `INavigationLeaveGuard` `Allow`/`Continue`/`Block` behavior under **Invariants**.

#### Phase 4 Final Checkpoint
```powershell
dotnet build dotnet/Pencil2.sln
dotnet test dotnet/tests/Pencil2.App.Tests/Pencil2.App.Tests.csproj
dotnet test dotnet/tests/Pencil2.Application.Tests/Pencil2.Application.Tests.csproj
dotnet test dotnet/tests/Pencil2.Domain.Tests/Pencil2.Domain.Tests.csproj
```
Verify all commands exit 0 with zero test failures and confirm `git status` shows changes strictly inside the Target Scope & File Boundary allowlist above.
