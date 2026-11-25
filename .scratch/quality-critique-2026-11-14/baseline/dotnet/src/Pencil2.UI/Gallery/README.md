# Pencil2.UI.Gallery

## Overview

Provides an interactive RTL WPF design-system showcase window (`GalleryWindow`) in the `Pencil2.UI.Gallery` namespace for inspecting theme color tokens, WCAG 2.x contrast ratios, icon glyphs, controls, dialogs, drawers, and toast notifications.

## Interface

- `[GalleryWindow.xaml.cs:GalleryWindow]` / `[GalleryWindow.xaml:GalleryWindow]` — `public partial class GalleryWindow : Window, INotifyPropertyChanged` with constructors `GalleryWindow()` and `GalleryWindow(ThemeManager? themes)`, event `PropertyChanged`, properties `ColorSamples` (`IReadOnlyList<ColorSample>`), `ContrastSamples` (`IReadOnlyList<ContrastSample>`), `IconSamples` (`IReadOnlyList<IconSample>`), `GridRows` (`IReadOnlyList<GridRowSample>`), `StatCards` (`IReadOnlyList<StatCardData>`), `Toasts` (`ObservableCollection<GalleryToast>`), `DismissToastCommand` (`ICommand`), `PageCommand` (`ICommand`), and `ThemeStatus` (`string`).
- `[GalleryWindow.xaml.cs:ColorSample]` — `public sealed record ColorSample(string Name, string Key, Brush Brush)`.
- `[GalleryWindow.xaml.cs:ContrastSample]` — `public sealed record ContrastSample(string Name, Brush Foreground, Brush Background, string Ratio, string Requirement, bool Pass)` with computed `Status` (`string`).
- `[GalleryWindow.xaml.cs:IconSample]` — `public sealed record IconSample(string Name, string Glyph)`.
- `[GalleryWindow.xaml.cs:GridRowSample]` — `public sealed record GridRowSample(string Code, string Name, string BirthDate, string Average)`.
- `[GalleryWindow.xaml.cs:GalleryToast]` — `public sealed record GalleryToast(string Message, string Severity)`.

## Invariants

- `[GalleryWindow.xaml.cs:GalleryWindow]` — `_themes` is always non-null, falling back to `new ThemeManager()` when `themes` is `null`.
- `[GalleryWindow.xaml.cs:AddToast]` — Caps `Toasts.Count` at a maximum of `4` items when adding toasts by evicting index `0` while `Toasts.Count > 4`.
- `[GalleryWindow.xaml.cs:Contrast]` / `[GalleryWindow.xaml.cs:BuildContrastSamples]` — Alpha-composites translucent backgrounds (`A < 255`) over `Pencil.Surface` and translucent foregrounds over the resolved background before computing WCAG 2.x luminance contrast (`Pass` requires ratio `>= 4.5` for text pairs and `>= 3.0` for `Pencil.BorderStrong` on `Pencil.Surface`), clamping RGB byte channels to `[0, 255]` in `[GalleryWindow.xaml.cs:Mix]`.
- `[GalleryWindow.xaml:GalleryWindow]` — Enforces `FlowDirection="RightToLeft"` at the window root and minimum window bounds `MinWidth="900"` and `MinHeight="640"`.

## Side Effects

- `[GalleryWindow.xaml.cs:GalleryWindow]` — Constructor applies theme resources to `Application.Current?.Resources` via `_themes.Apply(...)`, sets `DataContext = this`, resolves live resource brushes, and raises `PropertyChanged`.
- `[GalleryWindow.xaml.cs:ToggleTheme_Click]` / `[GalleryWindow.xaml.cs:RefreshThemeDependent]` — Calls `_themes.Toggle()` (mutating application resources and persisting theme settings), resolves `Pencil.*` brushes via `Application.Current?.TryFindResource`, rebuilds `ColorSamples` and `ContrastSamples`, and raises `PropertyChanged` for `ColorSamples`, `ContrastSamples`, and `ThemeStatus`.
- `[GalleryWindow.xaml.cs:ShowSampleDialog]` — Instantiates a modal `DialogWindow` owned by `GalleryWindow`, calls `ShowDialog()`, and updates `DialogResultText.Text` with the dialog result and optional `InputText`.
- `[GalleryWindow.xaml.cs:AddToast]` / `[GalleryWindow.xaml.cs:GalleryWindow.DismissToastCommand]` — Mutates the `Toasts` `ObservableCollection<GalleryToast>`.
- `[GalleryWindow.xaml.cs:OpenDrawer_Click]` — Mutates UI state by setting `DrawerSample.IsOpen = true`.

## Verification

- Run: `dotnet test dotnet/tests/Pencil2.App.Tests/Pencil2.App.Tests.csproj`
