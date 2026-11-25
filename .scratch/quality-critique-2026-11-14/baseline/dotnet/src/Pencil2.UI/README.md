# Pencil2.UI

## Overview

Core WPF presentation library and Arabic RTL design system for the Pencil2 desktop application. Hosts reusable UI custom controls, value converters, light and dark theme resource dictionaries, design tokens, typography, Segoe Fluent icon mappings, and an interactive component gallery under the `urn:pencil2-ui` XAML namespace.

## Interface

- `[Icons.cs:Icons]` — `public static class Icons` defining Segoe Fluent Icons / Segoe MDL2 Assets unicode code points for directional and application actions (`Search`, `Refresh`, `Add`, `Filter`, `Edit`, `Close`, `Delete`, `More`, `Save`, `Menu`, `Print`, `Settings`, `Import`, `People`, `Export`, `Calendar`, `Document`, `Theme`, `Info`, `Warning`, `Error`, `Success`, `CheckMark`, `ChevronDown`, `ChevronUp`, `Next`, `Previous`, `Back`, `Forward`).
- `[UiText.cs:UiText]` — `public static class UiText` defining canonical Arabic UI strings and display formatting patterns (`Busy`, `Retry`, `Close`, `Previous`, `Next`, `NoResults`, `ClearSearch`, `Cancel`, `Confirm`, `ThemeTooltip`, `DateRangeFrom`, `DateRangeTo`, `DateRangeStartName`, `DateRangeEndName`, `DateRangeOpenCalendar`, `DateRangePickStart`, `DateRangePickEndFormat`, `DateRangePickSingle`, `DateRangePresetToday`, `DateRangePresetTwoDays`, `DateRangePresetThreeDays`, `DateRangePresetWeek`, `PagerRangeFormat`).

## Invariants

- `[Icons.cs:Icons]` — Directional icon glyphs are explicitly mapped for right-to-left reading flow (`Next` is `\uE76B` / ChevronLeft, `Previous` is `\uE76C` / ChevronRight, `Back` is `\uE72A` / right arrow, `Forward` is `\uE72B`) because font glyphs are not mirrored by WPF `FlowDirection`.
- `[AssemblyInfo.cs]` — Maps namespaces `Pencil2.UI`, `Pencil2.UI.Controls`, and `Pencil2.UI.Converters` to XML namespace `urn:pencil2-ui` with prefix `ui`, and sets `ThemeInfo` to `ResourceDictionaryLocation.SourceAssembly`.

## Side Effects

- None

## Subdirectories & Boundaries

- Controls: [./Controls/README.md](./Controls/README.md) — Reusable RTL-aware WPF custom controls, modal dialogs, custom-drawn charts, pagination math, and attached properties.
- Converters: [./Converters/README.md](./Converters/README.md) — Reusable WPF `IValueConverter` implementations for boolean negation and null/empty-to-visibility transformations.
- Gallery: [./Gallery/README.md](./Gallery/README.md) — Interactive design-system showcase window (`GalleryWindow`) demonstrating tokens, WCAG contrast ratios, and controls.
- Theming: [./Theming/README.md](./Theming/README.md) — Light/dark theme dictionary swapping, reduced-motion preferences, and persistent JSON user theme settings.

## Verification

- Run: `dotnet test dotnet/tests/Pencil2.App.Tests/Pencil2.App.Tests.csproj`
