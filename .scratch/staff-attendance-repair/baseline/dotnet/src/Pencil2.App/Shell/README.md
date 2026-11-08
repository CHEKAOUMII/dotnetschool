# Shell

## Overview

Hosts the primary application window, sidebar navigation hierarchy, toast notifications, school year / cycle destination switcher bridge, and safe application shutdown backup coordination (`Pencil2.App.Shell`).

## Interface

- `[DestinationSwitchBridge.cs:DestinationSwitchBridge]` — `public sealed class DestinationSwitchBridge : IDestinationSwitcher` exposing `Attach(ShellViewModel)` and `SwitchAsync`.
- `[ShutdownCoordinator.cs:ShutdownCoordinator]` — `public sealed class ShutdownCoordinator` exposing `RequestCloseAsync(Action, TimeSpan)`, `WaitForExitBackupAsync(TimeSpan)`, `BackupAttempted`, and `IsCompleted`.
- `[SidebarMenu.cs:SidebarSection]` — `public sealed record SidebarSection(string Id, string Glyph, IReadOnlyList<string> PageIds)`.
- `[SidebarMenu.cs:SidebarMenu]` — `public static class SidebarMenu` exposing `Build(IEnumerable<string> allowedPageIds)`.
- `[ShellViewModel.cs:ToastItem]` — `public sealed class ToastItem(string message, MessageSeverity severity)`.
- `[ShellViewModel.cs:PageActivationRequest]` — `public sealed record PageActivationRequest(IPageActivation Page, CancellationToken Token)`.
- `[ShellViewModel.cs:SidebarItem]` — `public sealed class SidebarItem : ObservableObject`.
- `[ShellViewModel.cs:SidebarGroup]` — `public sealed class SidebarGroup : ObservableObject`.
- `[ShellViewModel.cs:ShellViewModel]` — `public sealed class ShellViewModel : PageViewModel, IDisposable` exposing `SwitchDestinationAsync`, `NavigateAsync`, and current page state.
- `[ShellWindow.xaml.cs:ShellWindow]` — `public partial class ShellWindow : Window` parameterless constructor.

## Invariants

- `[ShutdownCoordinator.cs:ShutdownCoordinator.RequestCloseAsync]` — Initiates routine exit backup with a 30-second default timeout; prevents re-entry while a backup is executing, and bypasses exit backup if database lifecycle is already closing.
- `[SidebarMenu.cs:SidebarMenu.Build]` — Filters sections by user-permitted page ids and places remaining accessible orphan pages into the trailing `more` category.
- `[DestinationSwitchBridge.cs:DestinationSwitchBridge.SwitchAsync]` — Returns `false` when shell view-model has not yet attached; otherwise routes destination switch through `ShellViewModel.SwitchDestinationAsync`.
- `[ShellWindow.xaml:ShellWindow]` — Window root layout enforces `FlowDirection="RightToLeft"`.

## Side Effects

- `[ShutdownCoordinator.cs:ShutdownCoordinator.RequestCloseAsync]` — Spawns asynchronous database backup creation to disk and triggers window close callbacks.
- `[ShellWindow.xaml.cs:ShellWindow]` — Invokes `InitializeComponent()` to construct visual tree.
- `[ShellViewModel.cs:ShellViewModel]` — Subscribes to navigation events, school year changes, and active cycle changes, triggering asynchronous UI updates.

## Verification

- Run: `dotnet test dotnet/tests/Pencil2.App.Tests/Pencil2.App.Tests.csproj`
