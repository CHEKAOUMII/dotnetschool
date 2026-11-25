# Shell

## Overview

Hosts the primary application window, sidebar navigation hierarchy, toast notifications, document preview container, school year / cycle destination switcher bridge, and safe application shutdown backup coordination (`Pencil2.App.Shell`).

## Interface

- `[DestinationSwitchBridge.cs:DestinationSwitchBridge]` — `public sealed class DestinationSwitchBridge : IDestinationSwitcher` exposing `Attach(ShellViewModel)` and `SwitchAsync(string?, string?, CancellationToken)`.
- `[ShutdownCoordinator.cs:ShutdownCoordinator]` — `public sealed class ShutdownCoordinator` exposing `ExitBackupTimeout`, `RequestCloseAsync(Action)` / `RequestCloseAsync(Action, TimeSpan)` / `RequestCloseAsync(Action, TimeSpan, bool presentFailure)`, `WaitForBackupAsync(TimeSpan)`, `BackupAttempted`, and `IsCompleted`.
- `[SidebarMenu.cs:SidebarSection]` — `public sealed record SidebarSection(string Id, string Glyph, IReadOnlyList<string> PageIds)`.
- `[SidebarMenu.cs:SidebarMenu]` — `public static class SidebarMenu` exposing `HomePageId`, `HomeGlyph`, `OtherSectionId`, `Sections`, and `Build(IEnumerable<string> allowedPageIds)`.
- `[ShellViewModel.cs:ToastItem]` — `public sealed class ToastItem(string message, MessageSeverity severity)`.
- `[ShellViewModel.cs:PageActivationRequest]` — `public sealed record PageActivationRequest(IPageActivation Page, CancellationToken Token)`.
- `[ShellViewModel.cs:SidebarItem]` — `public sealed class SidebarItem : ObservableObject`.
- `[ShellViewModel.cs:SidebarGroup]` — `public sealed class SidebarGroup : ObservableObject`.
- `[ShellViewModel.cs:ShellViewModel]` — `public sealed class ShellViewModel : PageViewModel, IDisposable` exposing `SidebarExpandedWidth` (230), `SidebarCollapsedWidth` (62), `Groups`, `CycleOptions`, `SchoolYearOptions`, `Toasts`, `DocumentPreview`, `CurrentContent`, `CurrentPageId`, `SwitcherState`, `Role`, `LoadCyclesAsync`, `SwitchCycleAsync`, `SwitchDestinationAsync`, `LoadSchoolYearsAsync`, `SwitchSchoolYearAsync`, `NavigateHomeAsync`, navigation/theme/toast commands, and `Dispose`.
- `[ShellWindow.xaml.cs:ShellWindow]` — `public partial class ShellWindow : Window` constructor accepting `(ShutdownCoordinator? shutdown = null, INavigationService? navigation = null, IDocumentOutputService? documents = null)`.

## Invariants

- `[ShutdownCoordinator.cs:RequestCloseAsync]` — Transitions `_state` via `Interlocked.CompareExchange` (`Idle -> Running -> Completed`) with a 30-second default timeout so at most one exit backup runs; skips backup if `DatabaseLifecycle.State == DatabaseLifecycleState.Closing`; `[ShutdownCoordinator.cs:WaitForBackupAsync]` waits only on an already-started `_backupTask` without starting a new one.
- `[SidebarMenu.cs:Build]` — Filters sections by user-permitted page ids (case-insensitive, excluding `HomePageId`), omits empty sections, and places remaining accessible orphan pages sorted ordinally into the trailing `"more"` section.
- `[DestinationSwitchBridge.cs:SwitchAsync]` — Returns `false` when `ShellViewModel` has not yet attached (`Attach` rejects `null`); otherwise routes destination switch through `ShellViewModel.SwitchDestinationAsync`.
- `[ShellViewModel.cs:ShellViewModel]` — Normalizes `Role` via `PageRegistry.ResolveRole`; `[ShellViewModel.cs:ExpandOnly]` enforces single-expanded-group accordion behavior; `[ShellViewModel.cs:OnNavigated]` cancels/disposes prior `_activationCts` so only one activation owns the current navigation token; `[ShellViewModel.cs:SwitchDestinationAsync]` checks `_navigation.CanLeaveAsync` before mutating active year/cycle and suppresses `ActiveYearChanged` re-entry; `[ShellViewModel.cs:OnToastRaised]` caps `Toasts` at 5 items.
- `[ShellWindow.xaml:ShellWindow]` — Window uses `FlowDirection="RightToLeft"` while the root `Grid` flips to `LeftToRight` to keep the sidebar on the physical right edge and restores `RightToLeft` on child regions; `[ShellWindow.xaml:PageContent]` stays in the visual tree (`Visibility="Collapsed"`) during preview; `[ShellWindow.xaml.cs:OnClosing]` cancels synchronous close while `_shutdown is not null && !_shutdown.IsCompleted`.

## Side Effects

- `[ShutdownCoordinator.cs:RequestCloseAsync]` — Shows/hides the backup overlay, launches `IBackupService.CreateBackupAsync(BackupReason.Routine, ...)` on `Task.Run`, logs errors, and invokes `close()`. Normal close awaits a localized backup-failure warning before closing; Windows session ending disables interactive failure presentation. A timeout cancels the backup token without starting another backup.
- `[ShellWindow.xaml.cs:ShellWindow]` — Invokes `InitializeComponent()`, registers implicit page `DataTemplate`s in `Window.Resources` via `RegisterPageTemplates()`, attaches DEBUG `Ctrl+Shift+G` gallery shortcut, and awaits `_navigation.CanLeaveAsync`, `_documents.CloseAsync()`, and `_shutdown.RequestCloseAsync(Close)` in `[ShellWindow.xaml.cs:OnClosing]`.
- `[ShellViewModel.cs:ShellViewModel]` — Subscribes to `_navigation.Navigated`, `_messages.ToastRaised`, and `_schoolYears.ActiveYearChanged`; switches active school year/cycle and refreshes navigation; creates 5-second auto-dismiss `ITimer`s for `Info`/`Success` toasts; unsubscribes and disposes timers/`_activationCts` in `[ShellViewModel.cs:Dispose]`.

## Verification

- Run: `dotnet test dotnet/tests/Pencil2.App.Tests/Pencil2.App.Tests.csproj`
