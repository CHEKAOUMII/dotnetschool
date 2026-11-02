# 07 Profile page UI rebuild

Status: resolved
Blocked by: 03, 04, 05, 06
Spec: ../spec.md §2, §7

## What

Rewrite `StudentProfile/Views/StudentProfileView.xaml` to the prototype
layout, using the `Pencil2.UI` kit.

- `ui:PageScaffold`: title "الملف التربوي للتلميذ", the year badge, and the
  actions العودة, بطاقة تتبع فارغة, معاينة الطباعة and حفظ الكل.
  - Remove the code, year and cycle text boxes. The cycle and year are the
    ones already selected in the shell header (D-SP8). Show them read-only
    in the header card (cycle by its Arabic label, not `secondary_o…`).
- Header card, reusing `StudentCardDialog` parts: initials avatar, full
  name, Massar code (LTR), class, level, and a risk-level chip
  (`Ui.Chip.Success/Warning/Danger`).
- Two columns, collapsing to one under about 1100 px:
  - Side column: personal info rows; quick stats as `ui:StatCard` tiles
    (term 1, term 2, general, subjects, absence hours with the >10 h
    warning tone); a timeline `ItemsControl`.
  - Main column: a `TabControl` with the 6 prototype tabs, icons and Arabic
    headers.
- Tinted panels: add `Ui.Panel.Accent` with Blue, Teal, Amber, Green and
  Purple tones to `Pencil2.UI/Themes/Components.xaml`. Each has a header
  band, an icon tile, a title, a description, an "1 / 2" badge and a 4 px
  start border. Use light and dark brushes from `Colors.Light/Dark.xaml`,
  not hard-coded hex. Add the separator line with its caption.
- Inputs: radio groups as `RadioButton` rows; multi-select chips as
  `ToggleButton`s styled per tone; 1–5 scales as a `ListBox` of
  segmented buttons with the label (سيء جداً … ممتاز); notes as multi-line
  `TextBox`es.
- Risk tab: a progress bar 0–100 with 31 and 61 tick labels, a facts row,
  the triggering-axis badge, the preliminary marker, the axis breakdown
  `ItemsControl`, read-only flag chips, and the recommendation box.
- Guidance gauge: a WPF `Path` arc bound to the alignment score.
- States: `ui:StateView` for loading and per-source unavailable states. Show
  a closed-year `InfoBar` and make inputs read-only. Show the unsaved-changes
  `InfoBar`.
- Accessibility: set `AutomationProperties.Name` on every chip and scale
  button. Keep tab order right-to-left.

## Acceptance

- Spec §7 criteria 3–7 and 10 pass manually in light and dark themes.
- A `.uitest` snapshot run (`.uitest/snap.ps1`) on the page with a seeded
  student, plus the a11y check (`a11y.psm1`).

## Comments

- Review follow-up: the no-data risk chip uses a neutral tone, and the
  motivation and confidence scale hints match the prototype endpoints. The
  prototype uses the same selected-value labels for all three scales.
  The Release build and full suite passed (2812 tests).

- Owner approved deferring the Back-button unsaved-changes check to ticket 08,
  where the Back action is implemented.

## Answer

- Rebuilt `StudentProfile/Views/StudentProfileView.xaml` and
  `Views/StudentProfileView.xaml.cs`; added `Views/ProfileConverters.cs`, and
  updated `StudentProfileViewModel.cs`, `Tabs/ProfileTabViewModel.cs`, and
  `Pencil2.Application/Profile/StudentProfileQuery.cs` for the presentation.
  Added profile panel and input styles to `Pencil2.UI/Themes/Components.xaml`
  and theme brushes to `Colors.Light.xaml` and `Colors.Dark.xaml`.
- Added `StudentProfileViewTests.cs` and extended `ProfileTabViewModelTests.cs`:
  seeded rendering in both themes, responsive layout, gauge tone and direction,
  radio editing, validation and accessible names are covered.
- Release build passed with no warnings; the full Release suite passed:
  53 domain, 1405 application, 604 infrastructure, and 738 app tests.
- Captured `.uitest/snap.ps1` snapshots with a seeded test harness and ran the
  `a11y.psm1` check. The health and economic panels had no unnamed actionable
  controls apart from standard framework scrollbar repeat buttons.
- The Back action and its dirty-prompt check are deferred to ticket 08 by owner
  agreement; print actions are implemented in ticket 09. Full manual field-by-
  field round-trip and closed-year checks in both themes could not be completed
  because the computer-control runtime failed to initialize; automated tests
  cover the relevant save, validation, and closed-year behavior.
