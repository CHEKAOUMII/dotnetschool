# Pencil2.UI.Theming

## Overview

Manages light/dark application theme resource dictionary swapping, reduced-motion preference propagation, persistent JSON user theme settings, and null-safe brush resource lookup in the `Pencil2.UI.Theming` namespace.

## Interface

- `[ThemeBrushes.cs:ThemeBrushes]` — `public static class ThemeBrushes` exposing `[ThemeBrushes.cs:ThemeBrushes.Get]` (`public static Brush Get(string resourceKey, Color fallback)`).
- `[ThemeBrushes.cs:ThemeResource]` — attached `BackgroundKey`, `BorderKey`, and `ForegroundKey` properties that bind `Border`/text surfaces through `DynamicResource`; use this when a brush key itself comes from a view-model.
- `[ThemeManager.cs:AppTheme]` — `public enum AppTheme { Light, Dark }`.
- `[ThemeManager.cs:ThemeManager]` — `public sealed class ThemeManager` with constructors `ThemeManager()` and `ThemeManager(string settingsPath)`, properties `Current` (`AppTheme`) and `ReducedMotion` (`bool`), and methods `SetTheme(AppTheme theme)`, `Toggle()`, and `Apply(ResourceDictionary? resources)`.

## Invariants

- `[ThemeBrushes.cs:ThemeBrushes.Get]` — Null-safe when `Application.Current` is `null`; returns `Application.Current.TryFindResource(resourceKey)` when it resolves to a `Brush`, and otherwise creates and freezes (`Freeze()`) a new `SolidColorBrush(fallback)`.
- `[ThemeManager.cs:ThemeManager.ThemeManager()]` — Defaults the settings file path to `%LOCALAPPDATA%\Pencil2\settings.json`.
- `[ThemeManager.cs:ThemeManager.Load]` — Missing files, corrupt JSON, type mismatches, or I/O exceptions never throw during construction and fall back to `(AppTheme.Light, false)`; JSON `"theme"` resolves to `AppTheme.Dark` iff its string value equals `"dark"` (exact ordinal match), and `"reducedMotion"` defaults to `false` when absent.
- `[ThemeManager.cs:ThemeManager.Apply]` — No-op when `resources` is `null`; ensures the `pack://` URI scheme is registered (`PackUriHelper.UriSchemePack`) and resolves `Colors.Light.xaml` or `Colors.Dark.xaml`. The two dictionaries must expose matching keys, enforced by `TokenParityTests`; the code does not maintain a hardcoded token count. It replaces or inserts the active dictionary in `resources.MergedDictionaries`.
- `[ThemeBrushes.cs:ThemeResource]` — Calling `SetResourceReference` keeps runtime bound timetable and other data-driven brushes synchronized when `ThemeManager` swaps the active color dictionary.
- `[ThemeManager.cs:ThemeManager.ApplyMotion]` — Sets `resources["Pencil.ReducedMotion"]` (overwriting the default `False` defined in `Themes/Tokens.xaml`) to `_reducedMotion` whenever `resources` is non-null, even if the color dictionary swap in `Apply` was a no-op.
- `[ThemeManager.cs:ThemeManager.Toggle]` — Strictly alternates `Current == AppTheme.Light ? AppTheme.Dark : AppTheme.Light` via `SetTheme`.
- `[ThemeManager.cs:ThemeManager.Save]` — Best-effort persistence that catches all `Exception` instances without rethrowing; invoked by `SetTheme` (and `Toggle`), whereas mutating `ReducedMotion` alone updates `Application.Current?.Resources` without calling `Save()`.

## Side Effects

- `[ThemeBrushes.cs:ThemeBrushes.Get]` — Queries `Application.Current?.TryFindResource(resourceKey)`.
- `[ThemeManager.cs:ThemeManager.ThemeManager(string)]` — Synchronously reads `_settingsPath` from disk (`File.Exists`, `File.ReadAllText`) via `[ThemeManager.cs:ThemeManager.Load]`.
- `[ThemeManager.cs:ThemeManager.ReducedMotion]` — Mutates `_reducedMotion` and writes `Application.Current.Resources["Pencil.ReducedMotion"] = value` when `Application.Current?.Resources` is non-null.
- `[ThemeManager.cs:ThemeManager.Apply]` — Triggers static `pack://` scheme registration (`PackUriHelper.UriSchemePack`), writes `resources["Pencil.ReducedMotion"]`, and mutates `resources.MergedDictionaries`.
- `[ThemeManager.cs:ThemeManager.SetTheme]` / `[ThemeManager.cs:ThemeManager.Toggle]` — Mutates `Current`, applies theme and motion resources to `Application.Current?.Resources`, and creates directories / writes JSON (`{"theme": "dark"|"light", "reducedMotion": bool}`) to `_settingsPath` (`Directory.CreateDirectory`, `File.WriteAllText`) via `[ThemeManager.cs:ThemeManager.Save]`.

## Verification

- Run: `dotnet test dotnet/tests/Pencil2.App.Tests/Pencil2.App.Tests.csproj`
