# Pencil2.UI.Converters

## Overview

Provides reusable WPF `IValueConverter` implementations in the `Pencil2.UI.Converters` namespace (mapped to XAML namespace `urn:pencil2-ui`) for boolean negation and visibility binding projections.

## Interface

- `[InverseBooleanConverter.cs:InverseBooleanConverter]` — `public sealed class InverseBooleanConverter : IValueConverter` with `Convert(object?, Type, object?, CultureInfo)` and `ConvertBack(object?, Type, object?, CultureInfo)`.
- `[InverseBooleanToVisibilityConverter.cs:InverseBooleanToVisibilityConverter]` — `public sealed class InverseBooleanToVisibilityConverter : IValueConverter` with `Convert(object?, Type, object?, CultureInfo)` and `ConvertBack(object?, Type, object?, CultureInfo)`.
- `[NullOrEmptyToVisibilityConverter.cs:NullOrEmptyToVisibilityConverter]` — `public sealed class NullOrEmptyToVisibilityConverter : IValueConverter` with `public bool Invert { get; set; }`, `Convert(object?, Type, object?, CultureInfo)`, and `ConvertBack(object?, Type, object?, CultureInfo)`.

## Invariants

- `[InverseBooleanConverter.cs:InverseBooleanConverter.Convert]` / `[InverseBooleanConverter.cs:InverseBooleanConverter.ConvertBack]` — Both methods negate `bool` inputs (`!b`) and return `DependencyProperty.UnsetValue` for `null` or any non-`bool` value, ignoring `targetType`, `parameter`, and `culture`.
- `[InverseBooleanToVisibilityConverter.cs:InverseBooleanToVisibilityConverter.Convert]` — Returns `Visibility.Collapsed` when `value is true`, and `Visibility.Visible` for `false`, `null`, or any non-`bool` value (never `Visibility.Hidden`).
- `[InverseBooleanToVisibilityConverter.cs:InverseBooleanToVisibilityConverter.ConvertBack]` — Always returns `Binding.DoNothing` without throwing.
- `[NullOrEmptyToVisibilityConverter.cs:NullOrEmptyToVisibilityConverter.Convert]` — Evaluates emptiness in order: `null => true`, `string s => s.Length == 0` (whitespace-only strings are treated as non-empty), `ICollection c => c.Count == 0`, `IEnumerable e => !e.Cast<object>().Any()`, and `_ => false`; computes `visible = Invert ? empty : !empty` (`[NullOrEmptyToVisibilityConverter.cs:NullOrEmptyToVisibilityConverter.Invert]` defaults to `false`) and returns `Visibility.Visible` or `Visibility.Collapsed` (never `Visibility.Hidden`).
- `[NullOrEmptyToVisibilityConverter.cs:NullOrEmptyToVisibilityConverter.ConvertBack]` — Unconditionally throws `NotSupportedException("NullOrEmptyToVisibilityConverter is one-way.")`.

## Side Effects

- None

## Verification

- Run: `dotnet test dotnet/tests/Pencil2.App.Tests/Pencil2.App.Tests.csproj`
