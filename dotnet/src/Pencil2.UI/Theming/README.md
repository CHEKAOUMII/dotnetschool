# Pencil2.UI.Theming

## Overview

Manages the Light, Dark, and Standard palettes, reduced-motion preferences, JSON theme settings, and null-safe brush lookup in `Pencil2.UI.Theming`.

## Interface

- `[ThemeBrushes.cs:ThemeBrushes]` — `public static class ThemeBrushes` exposing `[ThemeBrushes.cs:ThemeBrushes.Get]` (`public static Brush Get(string resourceKey, Color fallback)`).
- `[ThemeBrushes.cs:ThemeResource]` — attached `BackgroundKey`, `BorderKey`, and `ForegroundKey` properties that bind `Border`/text surfaces through `DynamicResource`; use this when a brush key itself comes from a view-model.
- `[ThemeManager.cs:AppTheme]` — `public enum AppTheme { Light, Dark, Standard }`.
- `[ThemeManager.cs:ThemeManager]` — `public sealed class ThemeManager` with a parameterless constructor and a constructor accepting a settings path and an optional failure callback. Exposes `Current`, `ReducedMotion`, `SetTheme`, `Toggle`, `CycleTheme`, and `Apply`.

## Invariants

- `[ThemeBrushes.cs:ThemeBrushes.Get]` — Null-safe when `Application.Current` is `null`; returns `Application.Current.TryFindResource(resourceKey)` when it resolves to a `Brush`, and otherwise creates and freezes (`Freeze()`) a new `SolidColorBrush(fallback)`.
- `[ThemeManager.cs:ThemeManager.ThemeManager()]` — Defaults the settings file path to `%LOCALAPPDATA%\Pencil2\settings.json`.
- `[ThemeManager.cs:ThemeManager.Load]` — Missing, unreadable, or malformed settings use Light with reduced motion off. The settings root is a JSON object. The `theme` setting accepts `light`, `dark`, and `standard`. The `reducedMotion` setting defaults to `false`.
- `[ThemeManager.cs:ThemeManager.Apply]` — Applies Dark and Standard palettes after the `Themes/Pencil.xaml` entry point. Light mode uses the default palette defined by `Pencil.xaml`. A standalone resource dictionary receives its own palette. `TokenParityTests` checks the effective palette keys.
- `[ThemeBrushes.cs:ThemeResource]` — Calling `SetResourceReference` keeps runtime bound timetable and other data-driven brushes synchronized when `ThemeManager` swaps the active color dictionary.
- `[ThemeManager.cs:ThemeManager.ApplyMotion]` — Sets `resources["Pencil.ReducedMotion"]` (overwriting the default `False` defined in `Themes/Tokens.xaml`) to `_reducedMotion` whenever `resources` is non-null, even if the color dictionary swap in `Apply` was a no-op.
- `[ThemeManager.cs:ThemeManager.Toggle]` — Strictly alternates `Current == AppTheme.Light ? AppTheme.Dark : AppTheme.Light` via `SetTheme`.
- `[ThemeManager.cs:ThemeManager.Save]` — Persists both preferences when either `SetTheme` or the `ReducedMotion` setter runs. I/O and access failures leave the preferences active in memory and are reported through the optional callback. Loading also reports JSON errors through that callback.

## Side Effects

- `[ThemeBrushes.cs:ThemeBrushes.Get]` — Queries `Application.Current?.TryFindResource(resourceKey)`.
- `[ThemeManager.cs:ThemeManager.Load]` — Reads the settings file synchronously during construction.
- `[ThemeManager.cs:ThemeManager.ReducedMotion]` — Updates the application motion resource when resources are available and saves both preferences.
- `[ThemeManager.cs:ThemeManager.Apply]` — Registers the `pack://` scheme, writes `resources["Pencil.ReducedMotion"]`, and updates the palette in the merged dictionaries.
- `[ThemeManager.cs:ThemeManager.SetTheme]` applies the selected theme and motion preference to the current application and saves both to `_settingsPath`. `Toggle()` and `CycleTheme()` call `SetTheme`.

## Verification

- Run: `dotnet test dotnet/tests/Pencil2.App.Tests/Pencil2.App.Tests.csproj`
