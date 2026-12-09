# Pencil2 design system

Status: approved at Checkpoint 1 (tokens, contrast, typography, and UX conventions signed off); colors finalised in Phase 1 (`ContrastTests` green, both themes). Phase 6 rollout complete (2026-10-23): every App view uses `PageScaffold`, the implicit control styles, `StateView`/`InfoBar`/`FormField`; `XamlDesignRulesTests` holds only the permanent `D-UI-SHELL` allowance. Visual review in both themes is recommended for runtime staging (CHECKPOINT 2/3). Source of truth: `src/Pencil2.UI/Themes/Colors.*.xaml`.
Source plan: `design-system-plan.md`. Resource keys: `Pencil.*` tokens (always `DynamicResource`), `Ui.*` styles/templates (`StaticResource`), `Shell.*` (ShellWindow only).

## 1. Colors

| Key | Role | Light | Dark |
|---|---|---|---|
| `Pencil.Background` NEW | Window/page background behind cards | `#F7F6F2` | `#111A2C` |
| `Pencil.Surface` | Cards, inputs, dialogs, grids | `#FFFEFB` | `#1E293B` |
| `Pencil.SurfaceAlt` | Hover, grid header, tiles | `#F3F1EC` | `#0F172A` |
| `Pencil.Sidebar` | Top bar and sidebar | `#F4F2ED` | `#182236` |
| `Pencil.Secondary` | Legacy quiet fill | `#FAF9F6` | `#232E45` |
| `Pencil.Border` NEW | Hairline (decorative) | `#DEDBD3` | `#3B4763` |
| `Pencil.BorderStrong` NEW | Input/button outline, ≥3:1 on Surface | `#8A877F` | `#64748B` |
| `Pencil.TextMain` | Body text | `#30323A` | `#E2E8F0` |
| `Pencil.TextMuted` | Secondary text, labels | `#656872` | `#94A3B8` |
| `Pencil.TextLight` | Placeholders, decorative icons | `#6B6E78` | `#8FA0B8` |
| `Pencil.Primary` | Primary fill, links, focus ring, active nav | `#42516A` | `#9AAACA` |
| `Pencil.PrimaryDark` | Primary hover/pressed | `#303D53` | `#8799BB` |
| `Pencil.PrimaryLight` | Charts, decorative | `#70819D` | `#BDC8E2` |
| `Pencil.PrimaryMist` | Selected row, active nav bg (translucent) | `#1442516A` | `#299AAACA` |
| `Pencil.OnPrimary` NEW | Text/icons on Primary and semantic fills | `#FFFFFF` | `#0F172A` |
| `Pencil.Success/Warning/Danger/Info` | Semantic text, icons, borders | Success `#2A7850`, Warning `#8F6212`, Danger `#B33F36`, Info `#376F7E` | Success `#5FBF8F`, Warning `#D4A04A`, Danger `#E2918A`, Info `#6FB3C4` |
| `Pencil.SuccessSoft/WarningSoft/DangerSoft/InfoSoft` NEW | Banner and chip backgrounds | `#E8F3EC` / `#FBF1DE` / `#FBE9E7` / `#E6F1F4` | `#263B45` / `#34373D` / `#363544` / `#283A4B` (semantic at 12% over Surface, stored opaque) |
| `Pencil.Neutral` | Neutral chip text | `#626A72` | `#9AA3B2` |
| `Pencil.Grade*` | Grade bands (domain) | Excellent `#2E7D32`, Good `#4F7A1A`, Average `#9A5B00`, Poor `#C62828` | Excellent `#4CAF50`, Good `#8BC34A`, Average `#FF9800`, Poor `#E57373` |
| `Pencil.Export` | Excel action | `#217346` | `#55B981` |
| `Pencil.FocusRing` | Focus halo fill | `#2E42516A` | `#2E9AAACA` |
| `Pencil.Overlay` NEW | Busy overlay, drawer scrim | `#66000000` | `#99000000` |

Contrast pairs enforced by test (translucent colors composited over `Surface`):
- Text ≥ 4.5:1 in both themes: `TextMain`/`TextMuted`/`TextLight` on `Surface`, `Background`, `SurfaceAlt`, `Sidebar`; `Primary` on `Surface`/`Background`; `OnPrimary` on `Primary`/`PrimaryDark`; `TextMain` on `PrimaryMist`-over-`Surface`; `Success/Warning/Danger/Info/Neutral` on `Surface` and own `*Soft`; `OnPrimary` on `Danger`; every `Grade*` on `Surface`.
- Non-text ≥ 3:1: `BorderStrong` on `Surface`/`Background`; `Primary` on `Surface`.
- All pairs are verified by `ContrastTests` in both themes. `Pencil.Accent` was removed in Phase 6; use `Pencil.Border`.
- Timetable application colors use complete `Pencil.Timetable.<category>.Background/Border/Text` triplets in each theme; `ContrastTests` verifies text and border contrast. Print remains independent from application theme.

## 2. Typography

Fonts (static TTFs, SIL OFL 1.1, `Fonts/OFL.txt`): `Pencil.FontMain` = IBM Plex Sans Arabic (Regular, SemiBold, Bold); `Pencil.FontDisplay` = Noto Kufi Arabic (SemiBold, Bold). Segoe UI fallback.

| Style | Font | Size | Weight | Color | Use |
|---|---|---|---|---|---|
| `Ui.Text.Display` | Display | 24 | Bold | TextMain | Hero numbers, login title |
| `Ui.Text.Title` | Display | 20 | Bold | TextMain | Page title (via PageScaffold) |
| `Ui.Text.Subtitle` | Display | 16 | SemiBold | TextMain | Section/card/dialog titles |
| `Ui.Text.Body` | Main | 14 | Regular | TextMain | Default |
| `Ui.Text.BodyStrong` | Main | 14 | SemiBold | TextMain | Emphasis, values |
| `Ui.Text.Muted` | Main | 14 | Regular | TextMuted | Descriptions, page subtitle |
| `Ui.Text.Label` | Main | 12 | SemiBold | TextMuted | Field labels, grid headers |
| `Ui.Text.Caption` | Main | 12 | Regular | TextMuted | Meta, counts, hints (never body) |

Window default: `FontFamily=Pencil.FontMain`, `FontSize=14`. No implicit `TextBlock`/`Label` style at application level.

## 3. Spacing, sizes, radii

- Spacing: `Pencil.Space.1..6` = 4, 8, 12, 16, 24, 32. Allowed literal Margin/Padding numbers in views: 0, 4, 8, 12, 16, 24, 32.
- Presets: `PagePadding` `24,20,24,16`; `CardPadding` `16`; `StackGap` `0,0,0,12`; `InlineGap` `0,0,8,0`.
- Control minimum heights in DIPs: `ControlHeightInline` 24, `ControlHeightCompact` 32, `ControlHeight` 36, and `ControlHeightLarge` 40 for startup actions.
- Button padding is defined in `Tokens.xaml`: compact `10,2`, standard `16,4`, and large `24,4`. Text buttons can expand when their content needs more room.
- Rows: `RowHeight` 36; `RowHeightComfortable` 44 (avatars).
- Radii: `RadiusSm` 6 (was 8); `RadiusMd` 10 (was 16); `RadiusPill` 999.
- Icons: 16 default; 14 in buttons; 20 empty states/banners; 32 large empty states.

## 4. Icons

Font `Segoe Fluent Icons, Segoe MDL2 Assets`, style `Ui.Icon` (decorative, `AccessibilityView=Raw`). Semantic names in `Icons.cs`:

Search E721 · Refresh E72C · Add E710 · Filter E71C · Edit E70F · Close E711 · Delete E74D · More E712 · Save E74E · Menu E700 · Print E749 · Settings E713 · Import E896 · People E716 · Export E898 · Calendar E787 · Document E8A5 · Theme E706 · Info E946 · Warning E7BA · Error EA39 · Success E930 · CheckMark E73E · ChevronDown E70D · ChevronUp E70E.
RTL directional: Next E76B, Previous E76C, Back E72A, Forward E72B. Never use raw chevrons in views.

## 5. Control styles (implicit, in `Controls.xaml`)

Every interactive style: `FocusVisualStyle=Ui.FocusVisual` (2px Primary rounded rect, margin -3). Disabled = opacity 0.45.

| Control | Spec |
|---|---|
| Button (implicit = secondary) | Minimum height 36, padding 16,4, radius Sm, Surface, 1px BorderStrong, hover SurfaceAlt, pressed Border |
| `Ui.Button.Primary` | Primary fill, OnPrimary, SemiBold; hover/pressed PrimaryDark |
| `Ui.Button.Danger` | Danger fill, OnPrimary; only for confirm of destructive dialogs |
| `Ui.Button.DangerOutline` | Surface, Danger text+border; destructive page actions |
| `Ui.Button.Ghost` | Transparent, Primary text; hover PrimaryMist |
| `Ui.Button.Icon` / `Ui.Button.Icon.Inline` | Square 36 or 24 DIP actions with ToolTip and AutomationProperties.Name |
| `Ui.Button.Toolbar` | Minimum height 32, padding 10,2. Compact primary, ghost and danger outline variants share these measurements. |
| `Ui.Button.Primary.Large` / `Ui.Button.Secondary.Large` | Minimum height 40, padding 24,4 |
| TextBox/PasswordBox | Minimum height 36, padding 8,0, radius Sm, 1px BorderStrong; focus border Primary + FocusRing halo; error border Danger; placeholder via `ui:Placeholder.Text` |
| ComboBox/Item | Full template, chevron icon, popup Surface/Border/radius Sm, item minimum height 36 |
| CheckBox | 18px box, radius 4; checked Primary + CheckMark in OnPrimary |
| DataGrid (+Header/Row/Cell) | Surface, 1px Border, radius Md, column headers only, horizontal lines Border, row 36, header 36 SurfaceAlt, hover SurfaceAlt, selected PrimaryMist; custom cell template (padding 12,0); `Ui.DataGrid.Comfortable` row 44; `Ui.Cell.Number/Center` LTR centered |
| ScrollBar | 8px thin, no arrows |
| ProgressBar | H4, track SurfaceAlt, fill Primary; static when `ReducedMotion` |
| TabControl/TabItem | Underline tabs, selected SemiBold + 2px Primary bar |
| Expander, GroupBox, ListView/ListBox, ToggleButton, ToolTip | See plan §5.5 |
| `Ui.Window` | Background `Pencil.Background`, TextMain, FontMain 14; applied explicitly on every Window |

## 6. Components

`PageScaffold`, `StateView`, `InfoBar`, `FormField`, `SearchBox`, `LookupPicker`, `PagerControl`, `StatCard`/`StatCardRow`, `DetailDrawer`, `DialogWindow`; styles `Ui.Chip*`, `Ui.Card*`, `Ui.FilterPanel`, `Ui.DropZone`; template `Ui.Toast`. APIs are specified in plan §5.6. Built-in Arabic texts live in `UiText.cs`. Large slot grids use the RTL-aware attached behaviors in `Pencil2.UI.Behaviors`; use WPF's native `DataGrid` navigation when it already satisfies the task.

Profile forms merge `Themes/ProfileForms.xaml` locally and apply `Ui.Profile.FormField`. It sets `FormField.LabelStyle` to `Ui.Profile.Label` (body size, main text color). Other forms retain the default `Ui.Text.Label`. Profile choices use `Ui.Profile.Radio`, `Ui.Profile.Toggle`, and `Ui.Profile.ScaleItem`; checked or selected states have a non-color indicator distinct from keyboard focus.
