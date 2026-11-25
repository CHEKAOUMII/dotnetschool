# Pencil2.UI

## Overview

Core WPF presentation library and Arabic RTL design system for the Pencil2 desktop application. Hosts reusable UI custom controls, value converters, light and dark theme resource dictionaries, design tokens, typography, Segoe Fluent icon mappings, and an interactive component gallery under the `urn:pencil2-ui` XAML namespace.

## Interface

- `[Icons.cs:Icons]` — `public static class Icons` defining Segoe Fluent Icons / Segoe MDL2 Assets unicode code points for directional and application actions (`Search`, `Refresh`, `Add`, `Filter`, `Edit`, `Close`, `Delete`, `More`, `Save`, `Menu`, `Print`, `Settings`, `Import`, `People`, `Export`, `Calendar`, `Document`, `Theme`, `Info`, `Warning`, `Error`, `Success`, `CheckMark`, `ChevronDown`, `ChevronUp`, `Education`, `Shield`, `Sparkles`, `TrendUp`, `Layers`, `Book`, `Sliders`, `Clock`, `Next`, `Previous`, `First`, `Last`, `Back`, `Forward`).
- `[UiText.cs:UiText]` — `public static class UiText` defining canonical Arabic UI strings and display formatting patterns (`Busy`, `Retry`, `Close`, `Previous`, `Next`, `NoResults`, `ClearSearch`, `Cancel`, `Confirm`, `ThemeTooltip`, `DateRangeFrom`, `DateRangeTo`, `DateRangeStartName`, `DateRangeEndName`, `DateRangeOpenCalendar`, `DateRangePickStart`, `DateRangePickEndFormat`, `DateRangePickSingle`, `DateRangePresetToday`, `DateRangePresetTwoDays`, `DateRangePresetThreeDays`, `DateRangePresetWeek`, `PagerRangeFormat`).
- `[Themes/Pencil.xaml]` / `[Themes/Generic.xaml]` / `[Themes/Controls.xaml]` — XAML resource aggregators under `Themes/`: `Pencil.xaml` merges `Tokens.xaml`, `Typography.xaml`, `Controls.xaml`, `Templates.Layout.xaml`, `Components.xaml`, and `Converters.xaml` (excluding color dictionaries so `App.xaml` merges `Colors.Light.xaml` first and `ThemeManager` swaps it); `Generic.xaml` merges `Templates.Layout.xaml`; `Controls.xaml` merges `Focus.xaml`, `Controls.Buttons.xaml`, `Controls.Inputs.xaml`, `Controls.Data.xaml`, and `Controls.Containers.xaml`.
- `[Themes/Tokens.xaml]` / `[Themes/Colors.Light.xaml]` / `[Themes/Colors.Dark.xaml]` — Non-color design tokens (`Pencil.FontMain`, `Pencil.FontDisplay`, `Pencil.FontIcons`, `Pencil.ReducedMotion`, font sizes, spacing scale, thickness presets, control/row heights including `Pencil.ControlHeightCompact`/`Pencil.ControlHeightLarge`/`Pencil.RowHeightComfortable`, and corner radii `Pencil.RadiusSm`/`Pencil.RadiusMd`/`Pencil.RadiusPill`) plus paired `SolidColorBrush` theme dictionaries (including `Pencil.Print.*` and `Pencil.Panel.*`).
- `[Themes/Templates.Layout.xaml]` / `[Themes/Components.xaml]` / `[Themes/Typography.xaml]` / `[Themes/Focus.xaml]` / `[Themes/Converters.xaml]` / `[Themes/ProfileForms.xaml]` — Default `ControlTemplate`s and keyed styles (`Ui.PageScaffold`, `Ui.StateView`, `Ui.SearchBox.InnerInput`, `Ui.Timetable.EmptyCell`, `Ui.Card*`, `Ui.Chip*`, `Ui.Panel.Accent*`, `Ui.Profile.*`, `Ui.Guidance.GaugeArc`, `Ui.DropZone`, `Ui.Toast`, `Ui.RosterCell`, `Ui.Text.*`, `Ui.Icon`, `Ui.FocusVisual`, and converter resources).

## Invariants

- `[Themes/Tokens.xaml]` / `[Themes/Typography.xaml:Ui.Icon]` — Icon sizes use `Pencil.IconSize.Sort` (10), `Small` (12), `Default` (16), `Accent` (20), `Empty` (24), and `Hero` (32), independently of text typography. Gallery samples keep their explicit demonstration sizes.
- `[Themes/Controls.Buttons.xaml:Ui.Button.Icon.Inline]` / `[Themes/Controls.Inputs.xaml:Style(DatePicker)]` / `[Themes/Templates.Layout.xaml:SearchBox]` — Standalone icon buttons remain 32×32. Inline clear/calendar buttons use `Pencil.ControlHeightInline` (24) so their enclosing input stays at the standard 32 minimum height; `DatePicker` retains `PART_TextBox`, `PART_Button`, and `PART_Popup` for WPF date entry and calendar selection.
- `[Icons.cs:Icons]` — Directional icon glyphs are explicitly mapped for right-to-left reading flow (`Next` is `\uE76B` / ChevronLeft, `Previous` is `\uE76C` / ChevronRight, `Back` is `\uE72A` / right arrow, `Forward` is `\uE72B`) because font glyphs are not mirrored by WPF `FlowDirection`.
- `[AssemblyInfo.cs]` — Maps namespaces `Pencil2.UI`, `Pencil2.UI.Controls`, and `Pencil2.UI.Converters` to XML namespace `urn:pencil2-ui` with prefix `ui`, and sets `ThemeInfo(ResourceDictionaryLocation.None, ResourceDictionaryLocation.SourceAssembly)`.
- `[Themes/Colors.Light.xaml]` / `[Themes/Colors.Dark.xaml]` — Both dictionaries maintain identical `SolidColorBrush` key sets (enforced by `TokenParityTests`) and must be referenced with `DynamicResource` for runtime theme swapping. Key counts are derived rather than copied.
- `[Themes/Tokens.xaml:Pencil.RadiusPill]` / `[Themes/Tokens.xaml:Pencil.ReducedMotion]` — `Pencil.RadiusPill` uses `CornerRadius` `6` instead of `999` because WPF `Border` clamps X/Y radii independently into an ellipse; `Pencil.ReducedMotion` defaults to `False` and is overwritten at the `Application` level by `ThemeManager`.
- `[Themes/Typography.xaml]` — Defines strictly keyed `TextBlock` styles (`Ui.Text.*`, `Ui.Icon`) with no implicit `TextBlock`/`Label` styles to avoid leaking into control templates; `Ui.Icon` enforces `FlowDirection="LeftToRight"` and `AutomationProperties.Name=""`.
- `[Themes/Templates.Layout.xaml:FormField]` / `[Themes/Controls.Inputs.xaml]` — `FormField` sets `IsTabStop="False"`, defaults `LabelStyle` to `Ui.Text.Label`, collapses `HintText` and reveals assertive `ErrorPanel`/`ErrorText` when `HasError="True"`; `TextBox`, `PasswordBox`, `ComboBox`, `DatePicker`, and `DateRangePicker` styles suppress default `Validation.ErrorTemplate` via `Ui.EmptyErrorTemplate` and highlight `Pencil.Danger` on `Validation.HasError="True"` or `ctl:FormField.HasError="True"`.

## Side Effects

- `[Themes/Controls.Data.xaml:Style(ProgressBar)]` — When `IsIndeterminate=True` and `ctl:Motion.IsReduced=False`, triggers `BeginStoryboard`/`RemoveStoryboard` on `SlideStoryboard` to continuously animate `SegmentShift.X`.
- `[Themes/Controls.Inputs.xaml:Style(PasswordBox)]` — Implicit `PasswordBox` style attaches `ctl:Placeholder.TrackPassword="True"` on styled instances.

## Subdirectories & Boundaries

- Controls: [./Controls/README.md](./Controls/README.md) — Reusable RTL-aware WPF custom controls, modal dialogs, custom-drawn charts, pagination math, and attached properties.
- Converters: [./Converters/README.md](./Converters/README.md) — Reusable WPF `IValueConverter` implementations for boolean negation and null/empty-to-visibility transformations.
- Gallery: [./Gallery/README.md](./Gallery/README.md) — Interactive design-system showcase window (`GalleryWindow`) demonstrating tokens, WCAG contrast ratios, and controls.
- Theming: [./Theming/README.md](./Theming/README.md) — Light/dark theme dictionary swapping, reduced-motion preferences, and persistent JSON user theme settings.

## Verification

- Run: `dotnet test dotnet/tests/Pencil2.App.Tests/Pencil2.App.Tests.csproj`
