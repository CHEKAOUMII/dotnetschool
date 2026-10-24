# Pencil2 shared design system: implementation plan

Audience: an implementation agent working in `d:\Projects\dotnetschool\dotnet`.
Goal: one shared design system (tokens, typography, control styles, components, UX rules) that every Pencil2 screen uses, built first, then proven on one pilot screen.

Scope of this plan: Phases 0–5 (design system plus pilot). Phase 6 (rollout to the remaining screens) is outlined so the guard tests and allowlists are set up for it, but it is executed later.

Status (2026-10-23): Phases 0–6 implemented. All App views are migrated, `Pencil.Accent` is removed, and the design-rule allowlist contains only the permanent `D-UI-SHELL` entry. Pending: the user's visual review in both themes (CHECKPOINT 2/3).

---

## 1. Current state (verified 2026-10-21)

- WPF, `net10.0-windows`, one desktop app: `src/Pencil2.App`. No UI kit; only `CommunityToolkit.Mvvm` 8.4.0. Central package management in `Directory.Packages.props`. `Directory.Build.props` sets `TreatWarningsAsErrors`, `Nullable`, `AnalysisMode=Recommended`, `EnforceCodeStyleInBuild`.
- Build gate: `pwsh -File build.ps1` (restore, Release build with `-warnaserror`, tests).
- Tokens: `src/Pencil2.App/Theming/Themes.xaml` holds 23 `Pencil.*` brushes, 2 fonts (`Pencil.FontMain`, `Pencil.FontDisplay`), 2 radii (`Pencil.RadiusSm`=8, `Pencil.RadiusMd`=16) and one style (`Pencil.Focusable`). It is the only dictionary merged in `App.xaml`.
- Dark mode: `src/Pencil2.App/Theming/ThemeManager.cs` overwrites brush keys in `Application.Resources` from a C# `DarkOverrides` dictionary and persists `%LOCALAPPDATA%\Pencil2\settings.json`. The theme is applied in the `ShellViewModel` constructor, so Login, Unlock and Setup always open in light mode.
- No spacing, font-size or control-size tokens. No implicit control styles: Button, TextBox, ComboBox and DataGrid render with stock Aero2 chrome, which ignores dark mode.
- `src/Pencil2.App/Common/SharedStyles.xaml` has 4 opt-in styles (`Pencil.Shared.*`); only `StageRulesView` merges it.
- Shared controls exist but no shipped view uses them: `PageScaffold`, `PagerControl`, `StatCard`, `StatCardRow`, `DetailDrawer`, `DebouncedSearchBox` (all in `Common/`).
- Converters are duplicated: `Common/SharedConverters.cs` and `Students/StudentsListConverters.cs` both define `GenderLabel` and `NullOrEmptyToVisibility`. `BooleanToVisibilityConverter` is redeclared per view under 3 different keys.
- Hardcoded values in the App XAML: about 45 hex colors (43 in `ImportCenterView.xaml`), about 150 `FontSize` literals (14 distinct sizes), about 670 Margin/Padding literals (88 distinct values), about 40 keyed `<Style>` blocks inside views (14 in `StudentsListView`, 9 in `DashboardView`, 7 in `TeachersView`).
- Brush tokens referenced with `StaticResource` do not repaint when the theme changes: `LoginWindow`, `UnlockWindow`, `SetupWindow`, `StatCard`, and the `Pencil.Focusable` rectangle in `Themes.xaml`.
- About 14 pages repeat the same footer: `<ProgressBar IsIndeterminate="{Binding IsBusy}" Width="120" Height="14"/>` plus a `StatusMessage` TextBlock. The bar stays visible when idle.
- Dialogs: `Services/Messaging.cs` (`WpfMessageService`) builds Confirm and Action windows in code with no styling. Bug: the Cancel text comes from key `"Dialog.Cancel"`, but `Resources/Strings.resx` defines `DialogCancel`, so the button shows `!Dialog.Cancel!`.
- Toasts: `ShellWindow.xaml` renders every toast as a Primary-colored border with `Foreground="White"`. Severity is ignored, and `ShellViewModel.DismissToastCommand` exists but nothing binds to it. In dark mode Primary becomes `#9AAACA`, and white text on it is about 2.3:1.
- Icons are inline `FontFamily="Segoe MDL2 Assets"` glyphs.
- Arabic RTL first. `ShellWindow` uses an LTR root grid so the sidebar stays on the physical right; each region switches back to RTL.
- Test conventions: `tests/Pencil2.App.Tests/Architecture/MvvmArchitectureTests.cs` scans source files with regexes and keeps a count-exact allowlist (`Allowance(Count, "D-HP…")`) with stale-entry detection. STA-thread helpers exist in `SidebarTests.cs` and `Common/SharedConvertersTests.cs`. Reuse both patterns.

## 2. Goals and non-goals

Goals
1. One source of truth for colors, type, spacing, sizes, radii, icons and focus.
2. Default (implicit) styles for every WPF control in use, so unmigrated pages also improve.
3. A small component set that covers the repeated page patterns: page header, filter bar, form field, card, banner, chip, state view, pager, dialog, toast.
4. Light and dark themes with verified WCAG AA contrast, applied before the first window opens.
5. Written UX rules and an Arabic action-word glossary.
6. Guard tests that stop new hardcoded values and shrink the existing ones phase by phase.
7. A pilot migration (`ImportCenterView`) that proves the system end to end.

Non-goals (do not do these in this plan)
- Functional bugs listed in `docs/code-review-2026-10-19.md` and `.workflow/xaml-bindings-report.md` (blank `SchoolNameText`, pages with no Load command, `UsersAdminView` password TextBox, and so on). Fix the `Dialog.Cancel` key only, because the dialog work touches that line anyway.
- Moving page strings to resx (decision L2 is still open).
- MVVM refactors, ViewModel splits, and the `DONE:` loading-toast convention.
- New NuGet packages (UI kits, charts, icon packs).
- Changing navigation, permissions or page registrations.

## 3. Operating rules for the implementing agent

- Work one phase at a time. At the end of each phase, run `pwsh -File build.ps1` from `dotnet/`; it must print `BUILD GREEN`.
- Stop at each CHECKPOINT and ask the user to review before continuing.
- Do not commit unless the user asks.
- No new package references. `Pencil2.UI` may reference `CommunityToolkit.Mvvm` (already pinned centrally) if a control needs a command; nothing else.
- New C# must pass the analyzers with warnings as errors (CA1305 culture-explicit formatting, CA1812 and so on). Keep code comments in the existing short style.
- Do not modify `fixtures/golden/*` or permission/navigation registries.
- When a regex guard test needs a new allowance, the decision string must start with `D-UI` and name the phase that removes it, for example `"D-UI-P6: StudentsList migration removes these"`.

## 4. Architecture

### 4.1 New project `src/Pencil2.UI`

A WPF class library that holds everything visual and domain-free. `Pencil2.App` references it; `Pencil2.UI` references no Pencil2 project.

```xml
<!-- src/Pencil2.UI/Pencil2.UI.csproj -->
<Project Sdk="Microsoft.NET.Sdk">
  <PropertyGroup>
    <TargetFramework>net10.0-windows</TargetFramework>
    <UseWPF>true</UseWPF>
    <RootNamespace>Pencil2.UI</RootNamespace>
  </PropertyGroup>
  <ItemGroup>
    <Resource Include="Fonts\*.ttf" />
  </ItemGroup>
  <ItemGroup>
    <InternalsVisibleTo Include="Pencil2.App.Tests" />
  </ItemGroup>
</Project>
```

Add it with `dotnet sln Pencil2.sln add src/Pencil2.UI/Pencil2.UI.csproj`. Add a `ProjectReference` from `Pencil2.App.csproj`, and a direct one from `tests/Pencil2.App.Tests` (clearer than relying on the transitive reference).

Layout:

```
src/Pencil2.UI/
  AssemblyInfo.cs            ThemeInfo + XmlnsDefinition("urn:pencil2-ui", …) + XmlnsPrefix("urn:pencil2-ui","ui")
  Icons.cs                   static class Icons: const string glyphs (semantic names)
  UiText.cs                  default Arabic texts for built-in component labels (one place)
  Fonts/                     static TTFs + OFL.txt
  Themes/
    Colors.Light.xaml        all Pencil.* brushes, light values
    Colors.Dark.xaml         same keys, dark values
    Tokens.xaml              fonts, font sizes, spacing, control sizes, radii, thickness presets
    Typography.xaml          Ui.Text.* TextBlock styles
    Controls.xaml            implicit control styles + Ui.Button.* variants + Ui.Window + Ui.FocusVisual
    Components.xaml          Ui.Card*, Ui.Chip*, Ui.FilterPanel, Ui.DropZone, Ui.DataGrid.* helpers
    Converters.xaml          Ui.BoolToVisibility, Ui.InverseBoolToVisibility, Ui.NullOrEmptyToVisibility,
                             Ui.NullOrEmptyToCollapsed, Ui.InverseBoolean
    Pencil.xaml              aggregator: merges Tokens, Typography, Controls, Components, Converters
    Generic.xaml             default templates for the templated controls in Controls/
  Controls/                  PageScaffold, StateView, InfoBar, FormField, SearchBox, PagerControl,
                             StatCard, StatCardRow, DetailDrawer, DialogWindow, Placeholder (attached)
  Converters/                generic converters (no domain knowledge)
  Theming/                   ThemeManager (moved), ThemeBrushes (moved)
  Gallery/GalleryWindow.xaml dev-only showcase of every token, style and component
```

`App.xaml` becomes:

```xml
<Application.Resources>
  <ResourceDictionary>
    <ResourceDictionary.MergedDictionaries>
      <!-- Index 0 is swapped by ThemeManager (Light/Dark). Keep it first. -->
      <ResourceDictionary Source="pack://application:,,,/Pencil2.UI;component/Themes/Colors.Light.xaml" />
      <ResourceDictionary Source="pack://application:,,,/Pencil2.UI;component/Themes/Pencil.xaml" />
    </ResourceDictionary.MergedDictionaries>
  </ResourceDictionary>
</Application.Resources>
```

### 4.2 Resource key conventions

| Kind | Prefix | Example | Reference with |
|---|---|---|---|
| Brush, font, size, radius, thickness token | `Pencil.` (keep existing keys) | `Pencil.Primary`, `Pencil.FontSize.Body`, `Pencil.ControlHeight` | `DynamicResource`, always |
| Style, template, converter | `Ui.` | `Ui.Button.Primary`, `Ui.Text.Title`, `Ui.BoolToVisibility` | `StaticResource` |
| Shell-only styles | `Shell.` | `Shell.SidebarItem` | `StaticResource`, inside `ShellWindow.xaml` only |

Rules:
- `Pencil.*` tokens are always `DynamicResource`, including inside `Pencil2.UI` styles and templates. This keeps theme switching working and avoids load-order problems between separately loaded dictionaries.
- A dictionary that uses `StaticResource Ui.X` (for example `BasedOn`) from another file must merge that file itself. WPF resolves `StaticResource` at load time within the dictionary's own scope.
- Rename `Pencil.Focusable` to `Ui.FocusVisual` and `Pencil.Shared.*` to `Ui.*` equivalents. Update `StageRulesView` and `StatCard` in the same change.

### 4.3 XAML namespace

`AssemblyInfo.cs` maps `Pencil2.UI`, `Pencil2.UI.Controls` and `Pencil2.UI.Converters` to `urn:pencil2-ui`. Views use `xmlns:ui="urn:pencil2-ui"`, so `ui:PageScaffold`, `{x:Static ui:Icons.Search}` and so on.

---

## 5. Design decisions (spec)

These are proposed values. Phase 0 copies them into `docs/ui/design-system.md` for user approval. Where a value is marked "verify", the contrast test in Phase 1 decides the final hex.

### 5.1 Color roles

Keep every existing key. Add the new keys marked NEW. Light values come from `Themes.xaml`; dark values come from `ThemeManager.DarkOverrides` (keys absent there keep the light value in the dark dictionary).

| Key | Role | Light | Dark |
|---|---|---|---|
| `Pencil.Background` NEW | Window/page background behind cards | `#F7F6F2` | `#111A2C` |
| `Pencil.Surface` | Cards, inputs, dialogs, grids | `#FFFEFB` | `#1E293B` |
| `Pencil.SurfaceAlt` | Hover, grid header, tiles | `#F3F1EC` | `#0F172A` |
| `Pencil.Sidebar` | Top bar and sidebar | `#F4F2ED` | `#182236` |
| `Pencil.Secondary` | Legacy quiet fill (keep) | `#FAF9F6` | `#232E45` |
| `Pencil.Border` NEW | Card/panel/divider hairline (decorative) | `#DEDBD3` | `#3B4763` |
| `Pencil.BorderStrong` NEW | Input and button outline, ≥3:1 on Surface | verify (≈`#8E8B84`) | verify (≈`#64748B`) |
| `Pencil.Accent` | Legacy alias of Border. Remove in Phase 6 | `#DEDBD3` | `#3B4763` |
| `Pencil.TextMain` | Body text | `#30323A` | `#E2E8F0` |
| `Pencil.TextMuted` | Secondary text, labels | `#656872` | `#94A3B8` |
| `Pencil.TextLight` | Placeholders, decorative icons | verify (current `#858892` fails 4.5:1) | `#8FA0B8` |
| `Pencil.Primary` | Primary fill, links, focus ring, active nav | `#42516A` | `#9AAACA` |
| `Pencil.PrimaryDark` | Primary hover/pressed | `#303D53` | `#8799BB` |
| `Pencil.PrimaryLight` | Charts, decorative | `#70819D` | `#BDC8E2` |
| `Pencil.PrimaryMist` | Selected row, active nav background (translucent) | `#1442516A` | verify (≈`#299AAACA`) |
| `Pencil.OnPrimary` NEW | Text/icons on Primary and semantic fills | `#FFFFFF` | `#0F172A` |
| `Pencil.Success` / `Warning` / `Danger` / `Info` | Semantic text, icons, borders | verify (light values must be darkened, see 5.1.1) | current dark values |
| `Pencil.SuccessSoft` / `WarningSoft` / `DangerSoft` / `InfoSoft` NEW | Banner and chip backgrounds | verify (≈`#E8F3EC` / `#FBF1DE` / `#FBE9E7` / `#E6F1F4`) | verify (≈ semantic color at 18% over Surface, stored opaque) |
| `Pencil.Neutral` | Neutral chip text | `#6C757D` | `#9AA3B2` |
| `Pencil.Grade*` | Grade bands (domain) | verify (current orange/green fail as text) | current |
| `Pencil.Export` | Excel action | `#217346` | `#55B981` |
| `Pencil.FocusRing` | Focus halo fill | `#2E42516A` | `#2E9AAACA` |
| `Pencil.Overlay` NEW | Busy overlay and drawer scrim | `#66000000` | `#99000000` |

#### 5.1.1 Required contrast pairs (enforced by test)

Text, at least 4.5:1, in both themes:
- `TextMain`, `TextMuted` and `TextLight` on `Surface`, `Background`, `SurfaceAlt` and `Sidebar`
- `Primary` on `Surface` and `Background`
- `OnPrimary` on `Primary` and on `PrimaryDark`
- `TextMain` on `PrimaryMist` composited over `Surface`
- `Success`, `Warning`, `Danger`, `Info` and `Neutral` on `Surface` and on their own `*Soft`
- `OnPrimary` on `Danger` (danger fill button)
- every `Grade*` on `Surface`

Non-text UI, at least 3:1:
- `BorderStrong` on `Surface` and `Background`
- `Primary` on `Surface` (focus ring and checkbox)

Translucent tokens (`#AARRGGBB` with alpha < FF) are alpha-composited over `Surface` before the ratio is computed. When a pair fails, adjust the light or dark value of the foreground token, keep its hue, and record the new hex in `docs/ui/design-system.md`. Known failures today, computed: light `Success` (#3F936C, about 3.7:1), `Warning` (#C18A33, about 3.0:1), `Danger` (#C45C53, about 4.2:1), `TextLight` (#858892, about 3.5:1), `GradeAverage` (#FF9800, about 2.2:1), and white on dark `Primary` (about 2.3:1, fixed by `OnPrimary`).

### 5.2 Typography

Fonts, bundled as static TTFs (not variable fonts; WPF only renders the default instance of a variable font):
- `Pencil.FontMain`: IBM Plex Sans Arabic, weights Regular, SemiBold and Bold, with Segoe UI fallback.
- `Pencil.FontDisplay`: Noto Kufi Arabic, weights SemiBold and Bold, with Segoe UI fallback.
- Both are SIL OFL 1.1. Ship `Fonts/OFL.txt`.

Token value format:

```xml
<FontFamily x:Key="Pencil.FontMain">pack://application:,,,/Pencil2.UI;component/Fonts/#IBM Plex Sans Arabic, Segoe UI</FontFamily>
```

Size tokens (`sys:Double`) and text styles:

| Style key | Font | Size token | Weight | Color | Use |
|---|---|---|---|---|---|
| `Ui.Text.Display` | Display | `Pencil.FontSize.Display` = 24 | Bold | TextMain | Dashboard hero numbers, login title |
| `Ui.Text.Title` | Display | `Pencil.FontSize.Title` = 20 | Bold | TextMain | Page title (only via PageScaffold) |
| `Ui.Text.Subtitle` | Display | `Pencil.FontSize.Subtitle` = 16 | SemiBold | TextMain | Section and card titles, dialog title |
| `Ui.Text.Body` | Main | `Pencil.FontSize.Body` = 14 | Regular | TextMain | Default text |
| `Ui.Text.BodyStrong` | Main | 14 | SemiBold | TextMain | Emphasis, values |
| `Ui.Text.Muted` | Main | 14 | Regular | TextMuted | Descriptions, page subtitle |
| `Ui.Text.Label` | Main | `Pencil.FontSize.Caption` = 12 | SemiBold | TextMuted | Field labels, grid headers |
| `Ui.Text.Caption` | Main | 12 | Regular | TextMuted | Meta, counts, hints. Never body text |

Window default: `FontFamily=Pencil.FontMain`, `FontSize=14`, inherited by all content.

Do not define an implicit `TextBlock` or `Label` style at application level. Implicit TextBlock styles in `Application.Resources` leak into control templates (DataGrid cells, ComboBox items, Button content) and break them. Typography is applied through keyed styles and inherited Window properties only.

### 5.3 Spacing, sizes, radii

- Spacing scale (`sys:Double`): `Pencil.Space.1`=4, `.2`=8, `.3`=12, `.4`=16, `.5`=24, `.6`=32.
- Allowed literal Margin/Padding numbers in app views: 0, 4, 8, 12, 16, 24, 32 (enforced by test).
- Thickness presets for the common cases: `Pencil.PagePadding` = `24,20,24,16`, `Pencil.CardPadding` = `16`, `Pencil.StackGap` = `0,0,0,12`, `Pencil.InlineGap` = `0,0,8,0`. In RTL a left margin is the visual end, so `InlineGap` separates siblings in horizontal stacks.
- Control heights: `Pencil.ControlHeight` = 32 (Button, TextBox, PasswordBox, ComboBox), `Pencil.ControlHeightCompact` = 28 (toolbars, pager, grid inline), `Pencil.ControlHeightLarge` = 40 (login and setup windows only).
- Grid row heights: `Pencil.RowHeight` = 36, `Pencil.RowHeightComfortable` = 44 (lists with avatars, such as StudentsList).
- Radii: `Pencil.RadiusSm` = 6 (inputs, buttons, chips; changes from 8), `Pencil.RadiusMd` = 10 (cards, panels, dialogs, toasts; changes from 16), `Pencil.RadiusPill` = 999.
- Icon sizes: 16 by default, 14 inside buttons, 20 in empty states and banners, 32 in large empty states.

### 5.4 Icons

- Font: `FontFamily="Segoe Fluent Icons, Segoe MDL2 Assets"` via style `Ui.Icon` (TextBlock, size 16, `AutomationProperties.AccessibilityView="Raw"` because icons are decorative; the parent control carries the name). Segoe Fluent Icons ships with Windows 11; Windows 10 falls back to MDL2, which uses the same code points for this set.
- `Icons.cs` uses semantic names. Verify each glyph in the gallery.

| Name | Glyph | Name | Glyph |
|---|---|---|---|
| Search | `\uE721` | Refresh | `\uE72C` |
| Add | `\uE710` | Filter | `\uE71C` |
| Edit | `\uE70F` | Close | `\uE711` |
| Delete | `\uE74D` | More | `\uE712` |
| Save | `\uE74E` | Menu | `\uE700` |
| Print | `\uE749` | Settings | `\uE713` |
| Import | `\uE896` | People | `\uE716` |
| Export | `\uE898` | Calendar | `\uE787` |
| Document | `\uE8A5` | Theme | `\uE706` |
| Info | `\uE946` | Warning | `\uE7BA` |
| Error | `\uEA39` | Success | `\uE930` |
| CheckMark | `\uE73E` | ChevronDown | `\uE70D` |
| ChevronUp | `\uE70E` | | |

- RTL directional icons: icon-font glyphs are not mirrored by `FlowDirection`, so `Icons.cs` exposes `Next` = `\uE76B` (ChevronLeft), `Previous` = `\uE76C` (ChevronRight), `Back` = `\uE72A` (points right in RTL) and `Forward` = `\uE72B`. Never use raw left/right chevrons in views.

### 5.5 Control specs (implicit styles in `Controls.xaml`)

Every interactive style sets `FocusVisualStyle="{StaticResource Ui.FocusVisual}"`: a 2px `Pencil.Primary` rounded rectangle at `Margin=-3`, via DynamicResource. Disabled state is root `Opacity=0.45` and no hover effects.

| Control | Spec |
|---|---|
| `Button` (implicit = secondary) | Height 32, padding 16,0, radius Sm, background Surface, 1px BorderStrong, TextMain, hover SurfaceAlt, pressed Border, cursor Hand |
| `Ui.Button.Primary` | Background Primary, OnPrimary text, SemiBold, no border, hover/pressed PrimaryDark |
| `Ui.Button.Danger` | Background Danger, OnPrimary text, hover darker (opacity 0.9). Only for the confirm button of destructive dialogs |
| `Ui.Button.DangerOutline` | Surface background, Danger text and 1px border. Destructive actions on pages (حذف) |
| `Ui.Button.Ghost` | Transparent, Primary text, no border, hover PrimaryMist. Tertiary and link-like actions |
| `Ui.Button.Icon` | Square 32×32, transparent, icon only. Requires `ToolTip` and `AutomationProperties.Name` |
| `Ui.Button.Toolbar` | Like the default, height 28, padding 10,0 |
| Icon plus text | Content = horizontal StackPanel: `Ui.Icon` (14) + 8 gap + text. Provide `Ui.ButtonContent` as a DataTemplate helper or document the pattern |
| `TextBox`, `PasswordBox` | Height 32 (TextBox with `AcceptsReturn=True`: auto height, padding 8), padding 8,0, radius Sm, Surface, 1px BorderStrong, focus border Primary (keep thickness 1 plus an outer 2px FocusRing halo, so no layout shift), error border Danger via `Validation.HasError`, `Validation.ErrorTemplate` set to an empty template (FormField shows the message). Placeholder via attached `ui:Placeholder.Text` |
| `ComboBox` + `ComboBoxItem` | Full template (toggle, content, chevron `ChevronDown`, popup). Base it on the WPF ComboBox template from Microsoft Learn "ComboBox Styles and Templates". Popup: Surface, 1px Border, radius Sm. Items: height 32, hover SurfaceAlt, selected PrimaryMist. Supports placeholder and editable mode |
| `CheckBox` | 18px box, radius 4, 1px BorderStrong; checked: Primary fill plus `CheckMark` glyph in OnPrimary; 8 gap to label |
| `DataGrid` | Background Surface, 1px Border, radius Md (wrap in a Border template), `HeadersVisibility=Column` (removes the row header and select-all corner, which ignore theming), `GridLinesVisibility=Horizontal`, `HorizontalGridLinesBrush=Border`, `RowHeight=36`, no alternating rows, `CanUserResizeRows=False`, `SelectionUnit=FullRow` |
| `DataGridColumnHeader` | Height 36, SurfaceAlt, `Ui.Text.Label` metrics, padding 12,0, bottom 1px Border, sort glyph `ChevronUp`/`ChevronDown` |
| `DataGridRow` | Hover SurfaceAlt, selected PrimaryMist with TextMain (no system highlight) |
| `DataGridCell` | Custom template (the stock one ignores `Padding`): Border with padding 12,0 and vertical center; no focus rectangle on cells; selected keeps TextMain |
| `Ui.DataGrid.Comfortable` | `BasedOn` implicit, `RowHeight=44` |
| `Ui.Cell.Number`, `Ui.Cell.Center` | TextBlock element styles for numeric and date columns: centered, `FlowDirection=LeftToRight` |
| `ScrollBar` | Thin: 8px track, transparent, thumb BorderStrong at 60% opacity with radius 4, hover TextLight, no arrow buttons |
| `ProgressBar` | Height 4, radius 2, track SurfaceAlt, fill Primary. Indeterminate: sliding segment, static when `ThemeManager.ReducedMotion` |
| `TabControl` / `TabItem` | Underline tabs: TextMuted, selected TextMain SemiBold with a 2px Primary bottom bar, 1px Border under the strip |
| `Expander` | Header row height 36, chevron that rotates, Subtitle text |
| `GroupBox` | Rendered as a card: Surface, Border, radius Md, header in `Ui.Text.Subtitle` |
| `ListView` / `ListBox` | Items height 36, hover SurfaceAlt, selected PrimaryMist |
| `ToggleButton` | Same as default Button; checked = PrimaryMist background, Primary text |
| `ToolTip` | Surface, 1px Border, radius Sm, padding 8,4, TextMain 12 |
| `Ui.Window` (keyed) | Background `Pencil.Background`, Foreground TextMain, FontFamily FontMain, FontSize 14, `UseLayoutRounding=True`, `SnapsToDevicePixels=True`. Implicit styles do not apply to Window subclasses, so every Window sets `Style="{StaticResource Ui.Window}"` |

### 5.6 Components

| Component | Type | API | Replaces |
|---|---|---|---|
| `PageScaffold` | templated `ContentControl` (Content = body) | `Title`, `Subtitle`, `Badge`, `Actions` (object, end edge), `Filters` (object, rendered inside `Ui.FilterPanel` when not null), `Footer` (object), `Padding` default `Pencil.PagePadding`, `Background` default `Pencil.Background` | Every hand-made page header. The existing UserControl in `Common/` has no consumers, so redesign freely and drop `ImportShortcut*` (use `Actions`) |
| `StateView` | templated `ContentControl` | `IsBusy`, `BusyText` (default "جارٍ التحميل…"), `IsEmpty`, `EmptyTitle`, `EmptyText`, `EmptyIcon`, `EmptyAction` (object), `ErrorText` (string; shown when not empty), `RetryCommand`, `Mode` = `Inline` or `Overlay` | The ProgressBar/StatusMessage footers, the ImportCenter overlay, StudentsList busy panel. Content shows when not busy/empty/error (inline) or always with the overlay above it (overlay mode) |
| `InfoBar` | templated `ContentControl` | `Severity` (Info/Success/Warning/Danger), `Title`, `Message`, `IsClosable`, `IsOpen`, Content = optional actions | ImportCenter hint/stale/departed banners |
| Chip | styles `Ui.Chip`, `Ui.Chip.Primary/Success/Warning/Danger/Neutral` on Border + inner TextBlock style `Ui.Chip.Text` | Pill radius, padding 10,2, Soft background, semantic text 12 SemiBold | Count badges, summary chips |
| Card | styles `Ui.Card` (Surface, 1px Border, radius Md, padding 16), `Ui.Card.Interactive` (hover BorderStrong, cursor Hand, keyboard focusable through a Button template variant `Ui.Button.Card`), `Ui.Card.Selected` state via `ui:Selection.IsSelected` attached bool (Primary 2px border, PrimaryMist background) | n/a | `CardBorderStyle`, `Journey.Card`, Teachers `StatCard`, `SlTileStyle` |
| `Ui.FilterPanel` | Border style | Surface, 1px Border, radius Md, padding 16,12, bottom margin 12 | `Pencil.Shared.FilterPanel`, StudentsList filter border |
| `FormField` | templated `ContentControl` | `Label`, `IsRequired` (adds Danger `*`), `Hint`, `Error` (string; Danger 12 text under the input), Content = input. Vertical layout: label (`Ui.Text.Label`, 4 gap) then input then hint or error | `Sl.FieldLabel`, `Pencil.Shared.FieldLabel`, ad-hoc label stacks |
| `SearchBox` | templated `Control` wrapping `DebouncedSearchBox` (move it) | `Text` (two-way), `Placeholder`, `DelayMs` default 300, search icon at start, clear button when not empty, `Ctrl+F` hint text optional | StudentsList search border and other search TextBoxes |
| `PagerControl` | move and restyle | Previous/Next with RTL icons, page buttons `Ui.Button.Toolbar`, current page `Ui.Button.Primary` compact, total text "عرض 1–20 من 340" in Caption | Sl.PageButton pager |
| `StatCard`, `StatCardRow` | move and restyle | Label, Value (Display), Hint, Severity accent | Teachers/Dashboard stat blocks |
| `DetailDrawer` | move and restyle | Overlay scrim, slides from the start edge (right in RTL), width 420, Esc closes | StudentsList card panel later |
| `Ui.DropZone` | Border style + dashed Rectangle template | 2px dashed BorderStrong, radius Md, hover/drag-over Primary dashes and PrimaryMist fill | ImportCenter drop area |
| `DialogWindow` | Window (XAML) | Title (Subtitle), severity icon, Message (Body), Detail (Muted), optional input with placeholder, button row; Esc cancels; focus restore; `SizeToContent=Height`, width 480 or 640 | Code-built dialogs in `Messaging.cs` |
| Toast template | DataTemplate `Ui.Toast` in Components | InfoBar-like compact card: severity icon + message + close `Ui.Button.Icon`; Surface background with 4px severity bar at start edge; max width 420 | Shell toast Border |

All built-in Arabic texts (busy text, pager labels, close tooltips) live in `UiText.cs` so they can move to resx in one step once L2 is decided.

---

## 6. Phases

### Phase 0: Decisions and docs (no code)

1. Create `docs/ui/design-system.md` (at most about 2 pages): section 5 of this plan as tables, flagged "verify" values left as-is until Phase 1.
2. Create `docs/ui/ux-rules.md` (at most about 2 pages) from Appendix A, including the glossary.
3. List the open questions at the top of `ux-rules.md`:
   - (a) the date display format: current `yyyy-MM-dd`, or `dd/MM/yyyy` (common in Moroccan school documents);
   - (b) whether the glossary words are approved by a native-speaking staff member;
   - (c) L2 (Arabic only vs ar/fr). Not blocking.

CHECKPOINT 1: the user approves the values, rules and glossary, or edits them. Apply edits to the docs and to section 5 assumptions before Phase 1.

### Phase 1: `Pencil2.UI` project, tokens, theme switching, fonts

1. Create the project (section 4.1), add it to the solution, add references, and create `AssemblyInfo.cs` with `[assembly: ThemeInfo(ResourceDictionaryLocation.None, ResourceDictionaryLocation.SourceAssembly)]` plus the XmlnsDefinition/XmlnsPrefix attributes.
2. Split `src/Pencil2.App/Theming/Themes.xaml` into `Themes/Colors.Light.xaml`, `Themes/Colors.Dark.xaml` and `Themes/Tokens.xaml`:
   - Dark values come from `ThemeManager.DarkOverrides`. Keys not overridden there (`Warning`, `GradeExcellent`, `GradeGood`, `GradeAverage`) repeat the light value.
   - Add the NEW keys from 5.1 and all size, spacing and radius tokens from 5.2–5.3.
   - Delete `Themes.xaml`.
3. Move `ThemeManager` to `Pencil2.UI/Theming` (namespace `Pencil2.UI.Theming`):
   - Keep its public API (`AppTheme`, `Current`, `ReducedMotion`, `SetTheme`, `Toggle`, `Apply(ResourceDictionary?)`) and the settings file format.
   - Replace the C# override table with dictionary swapping: `Apply` finds the merged dictionary whose `Source` ends with `Colors.Light.xaml` or `Colors.Dark.xaml` and replaces it at the same index. If neither exists (unit tests with a bare dictionary), it inserts the right one at index 0.
   - Remove the `_Pencil.LightBackup` mechanism.
   - Update usings and DI registrations (`Services/AppComposition.cs` or wherever `ThemeManager` is registered; grep), `ShellViewModel`, and `App.xaml.cs`.
4. Apply the persisted theme in `App.OnStartup`, before the Unlock/Setup/Login windows are created. Remove the `_themes.Apply(...)` call from the `ShellViewModel` constructor (line ~128) and keep its M1 comment intent at the new call site.
5. Change `StaticResource Pencil.*` to `DynamicResource` in `LoginWindow.xaml`, `UnlockWindow.xaml`, `SetupWindow.xaml` and `Common/StatCard.xaml` (keep `BasedOn` StaticResource, now pointing at `Ui.FocusVisual`-based styles).
6. Move `Pencil.Focusable` into `Controls.xaml` as `Ui.FocusVisual` (DynamicResource stroke) and update its consumers.
7. Fonts:
   - Download the static TTFs from the official sources: IBM Plex Sans Arabic from github.com/IBM/plex releases, Noto Kufi Arabic static instances from github.com/notofonts/arabic releases or Google Fonts.
   - Weights per 5.2. Add `OFL.txt`.
   - If network access is not available, stop and ask the user to drop the files into `src/Pencil2.UI/Fonts/`. The Segoe UI fallback keeps the app working meanwhile.
8. Move `ThemeBrushes` (from `Common/SharedConverters.cs`) to `Pencil2.UI/Theming`. Domain converters (`GradeColorConverter`, `GenderLabelConverter`) stay in the App.
9. Update `App.xaml` per 4.1. Create `Pencil.xaml` (aggregator) with the files that exist so far.
10. Tests in `tests/Pencil2.App.Tests/Theming/`:
    - `TokenParityTests`: parse both color XAML files as XML (`XDocument`) and assert identical key sets. Assert every key in `Tokens.xaml` is unique across all `Themes/*.xaml`.
    - `ContrastTests`: parse colors from both files, composite translucent colors over `Pencil.Surface`, and assert every pair in 5.1.1 using the WCAG 2.x relative luminance formula. Adjust token values until green, then copy the final hex values into `docs/ui/design-system.md`.
    - Update `ThemeManagerTests` to the new mechanism. Assert that light to dark to light swaps the dictionary and that `Pencil.Surface` resolves to the expected colors.
    - `ResourceDictionaryLoadTests` (STA thread; reuse the helper pattern from `SidebarTests.cs`): load every `Themes/*.xaml` through its pack URI. Touch `System.IO.Packaging.PackUriHelper.UriSchemePack` first, or create the `Application` once in a fixture, so the pack scheme is registered. Assert there are no exceptions.
    - `FontResourceTests`: `Fonts.GetFontFamilies(new Uri("pack://application:,,,/Pencil2.UI;component/Fonts/"))` contains both family names. Skip with a clear message if the font files are absent (7.).

Acceptance: build green. The app looks the same except the fonts. The theme toggle works on the Shell, and Login/Unlock/Setup open in the saved theme.

### Phase 2: Guard tests (ratchet)

Create `tests/Pencil2.App.Tests/Architecture/XamlDesignRulesTests.cs`, modeled on `MvvmArchitectureTests`: count per file, exact-count allowlist, stale-entry detection, decision strings starting with `D-UI`. It scans `src/Pencil2.App/**/*.xaml` (excluding `bin/obj`). XML comments are stripped before matching.

| Rule | Regex (applied to the file text) | Notes |
|---|---|---|
| R1 no hex colors | `"#[0-9A-Fa-f]{3,8}"` | Does not match glyph entities like `&#xE700;` |
| R2 no named colors on brush properties | `\b(Foreground\|Background\|BorderBrush\|Fill\|Stroke)="(?!\{)(?!Transparent")[A-Za-z]+"` | Also check `Property="(Foreground\|Background\|BorderBrush)" Value="(?!\{)[A-Za-z#]` in setters |
| R3 no FontSize literal | `FontSize="\d` and `Property="FontSize" Value="\d` | |
| R4 no static token reference | `StaticResource Pencil\.` | Also run this rule on `src/Pencil2.UI/**/*.xaml` with an empty allowlist |
| R5 no literal font family | `FontFamily="(?!\{)` | Covers `Segoe MDL2 Assets`; use `Ui.Icon` |
| R6 spacing scale | numbers inside `(Margin\|Padding)="([-\d.,\s]+)"`, each must be in {0,4,8,12,16,24,32} | Count the offending attributes |
| R7 no keyed styles in views | `<Style\s+x:Key=` | Inline unkeyed `ElementStyle` styles are fine. `ShellWindow.xaml` gets a permanent allowance for `Shell.*` styles: `"D-UI-SHELL: shell-only styles"` |
| R8 no local BooleanToVisibility | `<BooleanToVisibilityConverter` | Use `Ui.BoolToVisibility` |
| R9 windows use Ui.Window | each `*.xaml` whose root is `<Window` contains `Style="{StaticResource Ui.Window}"` | |

Generate the initial allowlist from the actual counts (write a throwaway helper or run the test once and copy the reported numbers). Assign each entry to the phase that removes it:

| Files | Decision |
|---|---|
| `ImportCenter/Views/ImportCenterView.xaml` | `D-UI-P5` |
| `Shell/ShellWindow.xaml`, `Startup/*.xaml`, `Students/Views/StudentCardDialog.xaml` | `D-UI-P4` (windows and toast) |
| all other views | `D-UI-P6` |

Also add `Pencil2.UI` to the scan for R4 only.

Acceptance: build green. Adding `Foreground="#FF0000"` anywhere in a view makes the test fail with a readable message (verify manually, then revert).

### Phase 3: Typography, implicit control styles, icons, Window style

1. `Typography.xaml`: the styles from 5.2.
2. `Controls.xaml`: everything in 5.5, including `Ui.FocusVisual`, `Ui.Icon` and `Ui.Window`. Only style controls the app uses; the current count is Button 98, TextBox 84, DataGrid 33, ComboBox 19, ProgressBar 18, CheckBox 7, PasswordBox 4, Expander 2, GroupBox 2, TabControl 1, ListView 1, ToggleButton 1. Add ScrollBar and ToolTip, which appear implicitly.
3. `Placeholder` attached property (`Placeholder.Text`), used by the TextBox, PasswordBox (PasswordBox needs an attached `HasPassword` helper updated on `PasswordChanged`) and ComboBox templates.
4. `Icons.cs` per 5.4.
5. Apply `Style="{StaticResource Ui.Window}"` to `ShellWindow`, `LoginWindow`, `UnlockWindow`, `SetupWindow` and `StudentCardDialog`. Set `ShellWindow` background to `Pencil.Background`.
6. Existing keyed button styles without `BasedOn` (for example `Sl.PrimaryButton`, `Shell.*`) keep working because they replace the implicit style. Do not touch page XAML in this phase, except where an implicit style visibly breaks a layout (for example a height of 32 clipping a dense toolbar). Fix those with the smallest local change and note them in the phase summary.
7. Tests:
   - `ViewSmokeTests` (STA, one shared `Application` with the App resources merged): instantiate every view type found in `PageRegistrations.All` plus the 5 windows, call `Measure`/`Arrange` at 1280×800, and assert there is no `XamlParseException` or missing-resource exception. This catches renamed keys at test time instead of at runtime.
   - If `App` cannot be constructed in tests, use `new Application()` and merge the two dictionaries from 4.1 manually.

Acceptance: build green. Every page renders with themed buttons, inputs, combos and grids in both themes, with no system-blue selection highlight in dark mode.

### Phase 4: Components, dialogs, toasts, gallery

1. Move `PageScaffold`, `PagerControl`, `StatCard`, `StatCardRow`, `StatCardData`, `DetailDrawer` and `DebouncedSearchBox` from `src/Pencil2.App/Common/` to `src/Pencil2.UI/Controls/`. Change namespaces and redesign them per 5.6. They have no consumers, so there are no call sites to update; grep to confirm. Update `SharedBlocksComposition.cs` if it references them.
2. Build the new controls from 5.6: `StateView`, `InfoBar`, `FormField`, `SearchBox`, plus the Card, Chip, FilterPanel and DropZone styles and the `Ui.Toast` template. Templates go in `Generic.xaml` (templated controls) or `Components.xaml` (styles).
3. `Converters.xaml` plus `Converters/`: the generic converters from 5.6. Remove the duplicate `NullOrEmptyToVisibilityConverter` and `GenderLabelConverter` from `Students/StudentsListConverters.cs`, and point `StudentsListView` at the shared ones (the only view change allowed in this phase). Update `SharedConvertersTests` namespaces.
4. Dialogs:
   - Add `Controls/DialogWindow.xaml` per 5.6.
   - Rewrite `WpfMessageService.BuildDialog`, `AddButtons` and `ActionAsync` (`src/Pencil2.App/Services/Messaging.cs`) to use it. Keep the `IMessageService` contract, RTL, Esc, focus restore, `RunOnUi`, the cancellation registration, and "Danger focuses Cancel".
   - Button order follows Appendix A. Use `Ui.Button.Danger` for `ConfirmType.Danger`, otherwise `Ui.Button.Primary`.
   - Fix `_localizer.GetString("Dialog.Cancel")` to `"DialogCancel"`.
5. Toasts:
   - In `ShellWindow.xaml`, use `ItemTemplate="{StaticResource Ui.Toast}"` and bind the close button to `DataContext.DismissToastCommand` of the Window.
   - In `ShellViewModel`, auto-dismiss Info and Success toasts after 5 s. Warning and Danger stay until dismissed.
   - Use an optional `TimeProvider` constructor parameter defaulting to `TimeProvider.System` and keep existing constructor call sites compiling.
   - Add a test in `ShellViewModelTests` with a hand-written manual `TimeProvider` subclass (no new package).
6. Shell content host: set `ContentControl Margin="0"`, because `PageScaffold` owns page padding. Unmigrated pages keep their own outer margins (most have 16).
7. Gallery:
   - Add `Pencil2.UI/Gallery/GalleryWindow.xaml`: tabs for Colors (swatches plus contrast ratios), Typography, Icons, Buttons (all variants × normal/hover/focus/disabled), Inputs (with placeholder, error, disabled), DataGrid (sample rows, comfortable variant, empty), Components (each in every state), Dialogs and Toasts (buttons that open each kind), and a theme toggle.
   - Open it from `ShellWindow` with `Ctrl+Shift+G`, wrapped in `#if DEBUG`.

CHECKPOINT 2: ask the user to open the gallery in a Debug build, in both themes, and approve. Give them a short checklist: colors, font rendering, control heights, focus ring visibility with Tab, dialog button order, toast behavior.

Acceptance: build green. `D-UI-P4` allowlist entries are removed, because the windows and toast are migrated. Close that loop: migrate `LoginWindow`, `UnlockWindow`, `SetupWindow` and `StudentCardDialog` to tokens and typography, and convert the Shell top bar and sidebar `FontSize`/`FontFamily` literals to typography and `Ui.Icon`.

### Phase 5: Pilot, `ImportCenterView`

Rewrite `src/Pencil2.App/ImportCenter/Views/ImportCenterView.xaml` on the system. Do not change `ImportCenterViewModel` except for bindings that the new components need (none expected). Keep `DropZone_Drop`/`DropZone_DragOver` code-behind.

| Current element (approx. line) | New |
|---|---|
| Title + description TextBlocks (36–37) | `ui:PageScaffold Title="مركز الاستيراد" Subtitle="…"` |
| Workflow hint border `#EFF6FF` (40–45) | `ui:InfoBar Severity="Info"` |
| Type cards `CardBorderStyle` (9–29, 48–85) | `Ui.Button.Card` items in a WrapPanel (keyboard-focusable, `Command=SelectCardCommand`), `ui:Selection.IsSelected="{Binding IsSelected}"`, title `Ui.Text.BodyStrong`, description `Ui.Text.Caption`, count `Ui.Chip.Neutral`, disabled reason `Ui.Text.Caption` in Danger. Note: `SelectCardCommand` exists on the VM (`ImportCenterViewModel.cs:87-100,287`). |
| Drop area (88–102) | `Ui.DropZone`; buttons: "اختيار ملف…" `Ui.Button.Primary` with `Icons.Document`, "معاينة وتدقيق" default, "حذف البيانات" `Ui.Button.DangerOutline` |
| Stale warning `#FEF3C7` (105–113) | `ui:InfoBar Severity="Warning"` with the CheckBox as content |
| Review panel (116–165) | `Ui.Card`; chips `Ui.Chip.Neutral/Success/Danger`; actions: Export and Copy as default buttons, "اعتماد الاستيراد" `Ui.Button.Primary` as the last button at the end edge; filter `ui:SearchBox`; rejects grid uses implicit DataGrid styles with `Ui.Cell.Number` for the row number |
| Departed students panel (from 168) | `ui:InfoBar Severity="Warning"` or `Ui.Card` with warning chip, depending on content density |
| Busy overlay `#80000000` (221–225) | `ui:StateView Mode="Overlay" IsBusy="{Binding IsBusy}" BusyText="جاري معالجة وتدقيق البيانات…"` |

Remove the `D-UI-P5` allowlist entries. The file must have zero R1–R8 violations.

CHECKPOINT 3: the user tests the page in both themes and, ideally, with 3–5 real users (the import workflow). Collect adjustments and apply them to the shared system, not to the page.

Acceptance: build green, ImportCenter has no local styles or literals, dark mode is fully readable, and keyboard-only use works (Tab through the cards, Enter selects, focus is visible).

### Phase 6: Rollout (outline; execute later, one PR-sized batch at a time)

Order and decisions (each batch removes its `D-UI-P6` entries for those files):
1. `StudentsListView`: delete the 14 `Sl.*` styles and the duplicate converters; use PageScaffold, FilterPanel, FormField, SearchBox, `Ui.DataGrid.Comfortable`, PagerControl and StateView.
2. `DashboardView`: delete the `Journey.*` styles; use Card, StatCard and the ProgressBar style.
3. `TeachersView`, `TeacherDetailView`, `TeacherEditorView`.
4. `StageRulesView`: replace `Pencil.Shared.*`, `GridBase` and `ToolbarButton`; delete `Common/SharedStyles.xaml`.
5. The plain pages, in small batches. Each gets PageScaffold, the implicit grid, StateView replacing the ProgressBar/StatusMessage footer, and FormField for filters:
   - AbsencesView, AbsenceWeeklyView, AbsenceAnalyticsView, CorrespondenceView
   - ExamsScheduleView, ExamsRoomsView, ProctorsView
   - GradesSheetsView, GradesResultsView
   - ReportsView, StaffView, TimetableView
   - SchoolIdentityView, SetupView, UsersAdminView
   - StudentProfileView, StudentFilesView, StudentMovementsView, StudentsStatusView, StudentEditorView
   - UnresolvedWorklistView
6. Final cleanup: remove `Pencil.Accent` (replace it with `Pencil.Border`). The R1–R8 allowlists should be empty except `D-UI-SHELL`.

Rule after Phase 6 starts: any PR that touches a view migrates that view fully.

---

## 7. Gotchas

- Implicit styles in `Application.Resources` apply to exact types only. `ShellWindow : Window` and page `UserControl` subclasses do not pick them up; use `Ui.Window` and inherited properties.
- Never add implicit `TextBlock`/`Label` styles at application level (see 5.2).
- A keyed style without `BasedOn` fully replaces the implicit style. When a variant should inherit the defaults, use `BasedOn="{StaticResource {x:Type Button}}"`.
- `DataGridCell`'s stock template ignores `Padding`; a custom template is required.
- Stock ComboBox and ScrollBar templates use system colors in their popup and arrows; only full templates make dark mode consistent.
- Code-built `Button`s (in `PagerControl.xaml.cs` and `Messaging.cs`) get implicit styles too. Variants must be assigned with `SetResourceReference(StyleProperty, "Ui.Button.Primary")`.
- `FlowDirection=RightToLeft` mirrors layout but not icon glyphs; use the semantic `Icons.Next`/`Previous`.
- Dates and numbers inside RTL text: put numeric and date cells in `FlowDirection=LeftToRight` TextBlocks (`Ui.Cell.Number`) so separators do not reorder.
- `DynamicResource` works on any dependency property, including `CornerRadius`, `Thickness` and `Double`, but not on non-DP CLR properties. If one is hit, use a style setter.
- WPF tests that create `FrameworkElement`s must run on an STA thread, and pack URIs need the `pack://` scheme registered before use.
- `AnalysisMode=Recommended` with warnings as errors: converters need `CultureInfo`-aware parsing, and public types in `Pencil2.UI` need XML-doc-friendly names. Fix warnings; do not suppress them unless an existing suppression pattern exists.

---

## Appendix A: UX rules (source for `docs/ui/ux-rules.md`)

Page layout
- Every page uses `PageScaffold`: title (one per page), optional subtitle, actions at the end edge (visual left in RTL), filters, body, footer.
- At most one Primary button per page header and one per dialog. Destructive page actions use `DangerOutline`.
- Header action order, in reading order (right to left): secondary actions first, Primary last, so Primary sits at the far end (left).

Dialogs
- Ask for confirmation only for destructive or hard-to-undo actions: delete, clear imported data, commit an import that overwrites, bulk status changes. Do not confirm reversible saves.
- Buttons are aligned to the end edge (left). Reading order is Primary first, then Cancel, so the Primary button is the right one of the pair. Danger dialogs focus Cancel by default; other dialogs focus Primary. Esc always cancels.
- Button labels are verbs from the glossary, ideally with the object: "حذف 12 تلميذًا", not "موافق". Never use "OK", "نعم" or "لا" for actions.

Forms and validation
- Use `FormField` for every input: label above, required marker `*`, hint below.
- Validate on save, not on every keystroke (except format masks). On a failed save: show the inline error under each field, add an `InfoBar Danger` summary at the top if there are 2 or more errors, and move focus to the first invalid field. Save stays enabled.
- Error text says what is wrong and how to fix it: "رقم مسار يجب أن يتكون من حرف و9 أرقام", not "قيمة غير صالحة". Never show exception messages or codes alone.

Feedback
- Success after an action: Success toast, auto-dismissed after 5 s.
- Failure: Danger toast (stays until closed) for background or one-off actions, or `InfoBar Danger` in the page when the page cannot be used until it is fixed.
- Loading under about 300 ms: show nothing. Longer: `StateView` busy (inline for page loads, overlay for blocking operations like import). The rest of the app stays usable.

Empty states
- Distinguish "no data yet" (icon, one sentence, and the action that creates data, for example "استيراد التلاميذ") from "no results for these filters" (one sentence plus "مسح التصفية").

Tables
- Row height 36 (44 when rows have avatars). No zebra striping; hover and selection highlights instead.
- Text columns align to the start; numbers, dates, codes and counts are centered and LTR. The header uses the same alignment as its column.
- Paging is 20 rows per page with `PagerControl` at the bottom, showing "عرض 1–20 من N".
- Date format: dd/MM/yyyy everywhere per the CHECKPOINT 1 decision (all 5 views, 2 hints, and print converted to dd/MM/yyyy).

Keyboard and accessibility
- Every interactive element is reachable with Tab in visual reading order and shows the focus ring.
- Shortcuts, the same on every page where they apply: `Ctrl+F` search, `Enter` in search applies, `Esc` closes drawer or dialog, `Ctrl+S` save in editors, `Ctrl+P` print, `F5` refresh.
- Icon-only buttons need a `ToolTip` and `AutomationProperties.Name`.
- Contrast follows 5.1.1. Never convey state by color alone; pair it with an icon or text.
- Full WCAG conformance needs manual testing with assistive technology; these rules cover the basics only.

Glossary (approved at CHECKPOINT 1)

| Action | Arabic label | Notes |
|---|---|---|
| Save | حفظ | Editors |
| Save changes | حفظ التعديلات | When editing existing data |
| Cancel | إلغاء | Dialogs, editors |
| Close | إغلاق | Panels, drawers, read-only dialogs |
| Add / New | إضافة | Replace "جديد" |
| Edit | تعديل | |
| Delete | حذف | Always confirm |
| Search | بحث | Label; the placeholder describes the fields |
| Filter / Clear filters | تصفية / مسح التصفية | |
| Refresh | تحديث | |
| Import | استيراد | |
| Export | تصدير | |
| Print / Print preview | طباعة / معاينة الطباعة | |
| Preview and check (import) | معاينة وتدقيق | |
| Commit import | اعتماد الاستيراد | Replace "اعتماد وحفظ" |
| Confirm | تأكيد | Generic dialog Primary only when no better verb exists |
| Retry | إعادة المحاولة | Error states |
| Previous / Next | السابق / التالي | Pager, wizards |
| Back | رجوع | |
| Loading | جارٍ التحميل… | Default busy text |
