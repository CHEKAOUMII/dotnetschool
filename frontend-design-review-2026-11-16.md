# Pencil2 (`dotnetschool`) — Frontend & UI Design Review

**Date:** 2026-11-16  
**Scope:** `Pencil2.UI` Design System (15 XAML dictionaries + custom controls) & `Pencil2.App` Desktop Views, Windows, and Print/PDF Document Renderers (55 XAML views/windows + C# document builders)  
**Reference Standards:** [`.impeccable.md`](file:///D:/Projects/dotnetschool/.impeccable.md), [`GLOSSARY.md`](file:///D:/Projects/dotnetschool/GLOSSARY.md), and the `$frontend-design` skill framework ([`SKILL.md`](file:///D:/Projects/dotnetschool/skills/frontend-design/SKILL.md), [`color-system.md`](file:///D:/Projects/dotnetschool/skills/frontend-design/references/color-system.md), [`typography-system.md`](file:///D:/Projects/dotnetschool/skills/frontend-design/references/typography-system.md), [`decision-trees.md`](file:///D:/Projects/dotnetschool/skills/frontend-design/references/decision-trees.md), [`ux-psychology.md`](file:///D:/Projects/dotnetschool/skills/frontend-design/references/ux-psychology.md)).

---

## 1. Executive Summary & Design Scorecard

**Pencil2** is an Arabic-first, Right-to-Left (RTL) Windows desktop (WPF) school administration system designed for Moroccan public schools (الإعدادي / التأهيلي). Its stated aesthetic direction in [`.impeccable.md`](file:///D:/Projects/dotnetschool/.impeccable.md) is **calm, clear, administrative, trustworthy, and low-noise**—supporting long daily work sessions in both Light and Dark themes while producing clean, official white-paper printouts.

Across 70 XAML files, the foundational `Pencil2.UI` design system exhibits **exceptional token hygiene**: zero hardcoded hex colors in XAML views outside the theme dictionaries, zero `StaticResource` leaks on `Pencil.*` tokens, a 43-key 1:1 parity between Light and Dark palettes, and deliberate Arabic typography (`IBM Plex Sans Arabic` + `Noto Kufi Arabic`).

However, our audit uncovered **several concrete visual bugs in feature views** (including 6 views referencing non-existent `Pencil.SurfaceBg` and `Pencil.BorderDefault` resource keys, an unstyled border in `GradesSheetsView.xaml`, and a nested `PageScaffold` double-header inside `TeacherWorkspaceView.xaml`), alongside **workflow and UX inconsistencies** across secondary modules (`Grades`, `Absences`, `Staff`, and `TeacherWorkspace`).

| Dimension | Score | Assessment Summary |
| :--- | :---: | :--- |
| **1. Color System & Atmospheric Polarity** | **9.0 / 10** | 43-key Light/Dark parity in [`Colors.Light.xaml`](file:///D:/Projects/dotnetschool/dotnet/src/Pencil2.UI/Themes/Colors.Light.xaml) & [`Colors.Dark.xaml`](file:///D:/Projects/dotnetschool/dotnet/src/Pencil2.UI/Themes/Colors.Dark.xaml); warm paper `#F7F8FA` light canvas and calm slate-indigo `#4353B5` primary. Marred only by 2 non-existent token names used in 6 views and hardcoded C# timetable hex colors. |
| **2. Typography & Arabic RTL Hierarchy** | **9.2 / 10** | Strong font pairing (`IBM Plex Sans Arabic` body + `Noto Kufi Arabic` display) in [`Tokens.xaml`](file:///D:/Projects/dotnetschool/dotnet/src/Pencil2.UI/Themes/Tokens.xaml#L7-L9), explicit LTR isolation for numeric/date cells (`Ui.Cell.Number`), and RTL-aware icon semantics in [`Icons.cs`](file:///D:/Projects/dotnetschool/dotnet/src/Pencil2.UI/Icons.cs#L15-L21). |
| **3. Layout, Spatial Rhythm & Shell** | **7.8 / 10** | Flagship screens ([`DashboardView.xaml`](file:///D:/Projects/dotnetschool/dotnet/src/Pencil2.App/Dashboard/Views/DashboardView.xaml), [`StudentProfileView.xaml`](file:///D:/Projects/dotnetschool/dotnet/src/Pencil2.App/StudentProfile/Views/StudentProfileView.xaml)) are well-proportioned. Secondary views suffer from nested `PageScaffold` headers, ragged `WrapPanel` forms, and inconsistent school-year badges. |
| **4. Component Library & Ergonomics** | **8.4 / 10** | Cohesive `Ui.*` styles, negative-margin focus halos that prevent layout shift, and dedicated [`PageScaffold`](file:///D:/Projects/dotnetschool/dotnet/src/Pencil2.UI/Controls/PageScaffold.cs), [`StateView`](file:///D:/Projects/dotnetschool/dotnet/src/Pencil2.UI/Controls/StateView.cs), and [`PagerControl`](file:///D:/Projects/dotnetschool/dotnet/src/Pencil2.UI/Controls/PagerControl.cs). Under-utilized in `GradesSheetsView` and `AbsencesView`. |
| **5. Print & Official Document Design** | **8.5 / 10** | [`PdfDocumentTheme.cs`](file:///D:/Projects/dotnetschool/dotnet/src/Pencil2.App/Common/Documents/PdfDocumentTheme.cs) and [`TeacherDocumentPdf.cs`](file:///D:/Projects/dotnetschool/dotnet/src/Pencil2.App/Teachers/Documents/TeacherDocumentPdf.cs) strictly enforce white-paper/black-ink isolation regardless of dark mode, with clean 2-page A4 personal forms (`الورقة الشخصية`). Legacy `FlowDocument` builders use raw WPF `Brushes.*`. |
| **6. Accessibility & Motion Discipline** | **8.8 / 10** | `AutomationProperties.LiveSetting`, high-contrast focus visuals ([`Focus.xaml`](file:///D:/Projects/dotnetschool/dotnet/src/Pencil2.UI/Themes/Focus.xaml)), [`Pencil.ReducedMotion`](file:///D:/Projects/dotnetschool/dotnet/src/Pencil2.UI/Themes/Tokens.xaml#L75), and a built-in WCAG contrast checker in [`GalleryWindow.xaml`](file:///D:/Projects/dotnetschool/dotnet/src/Pencil2.UI/Gallery/GalleryWindow.xaml#L64-L108). |
| **Overall Design Maturity** | **8.6 / 10** | **Production-grade design system with targeted view-level regressions to fix.** |

---

## 2. What Works Exceptionally Well

### 2.1 Zero-Leak Token Architecture & Dual-Theme Parity
- **100% `DynamicResource` compliance on theme brushes:** Every single reference to `Pencil.*` across all 70 XAML files uses `{DynamicResource ...}`, ensuring live runtime theme switching via [`ThemeManager.cs`](file:///D:/Projects/dotnetschool/dotnet/src/Pencil2.UI/ThemeManager.cs) without stale brushes.
- **Tinted neutrality over harsh pure white/black:**
  - **Light Theme ([`Colors.Light.xaml`](file:///D:/Projects/dotnetschool/dotnet/src/Pencil2.UI/Themes/Colors.Light.xaml#L6-L31)):** Pairs a cool alabaster background (`#F7F8FA`) with elevated white cards (`#FFFFFF`), a muted surface (`#EEF1F6`), deep slate ink (`#141824`), and a calm institutional indigo-slate primary (`#4353B5`).
  - **Dark Theme ([`Colors.Dark.xaml`](file:///D:/Projects/dotnetschool/dotnet/src/Pencil2.UI/Themes/Colors.Dark.xaml#L6-L31)):** Uses carbon-slate surfaces (`#0E121B` background, `#161B26` surface, `#1E2534` muted surface) with desaturated periwinkle accents (`#9BA8F0`) and soft semantic fill tokens (`#143326` success soft, `#3B181E` danger soft) that prevent eye strain during evening administrative work.
- **Built-in Design System Verification ([`GalleryWindow.xaml`](file:///D:/Projects/dotnetschool/dotnet/src/Pencil2.UI/Gallery/GalleryWindow.xaml#L36-L108)):** The UI project includes an interactive gallery with live WCAG 2.x contrast ratio calculations for foreground/background pairs across both themes.

### 2.2 Bidirectional (RTL + Numeric LTR) Engineering
- **Intentional Arabic Typeface Selection ([`Tokens.xaml:7-9`](file:///D:/Projects/dotnetschool/dotnet/src/Pencil2.UI/Themes/Tokens.xaml#L7-L9)):** Uses `IBM Plex Sans Arabic` for high-legibility UI and tabular data, paired with `Noto Kufi Arabic` (`Pencil.FontDisplay`) for authoritative headers and `Cascadia Mono` (`Pencil.FontMono`) for codes.
- **Bidi Isolation for Identifiers & Numbers:** [`Controls.Data.xaml:299-304`](file:///D:/Projects/dotnetschool/dotnet/src/Pencil2.UI/Themes/Controls.Data.xaml#L299-L304) defines `Ui.Cell.Number` with `FlowDirection="LeftToRight"` and `TextAlignment="Right"`, ensuring Massar codes, CINs, PPRs, dates (`yyyy-MM-dd`), and phone numbers never scramble slashes or minus signs in an RTL grid while remaining right-aligned with Arabic column headers.
- **Physical Right-Edge Sidebar Pinning ([`ShellWindow.xaml:128-137`](file:///D:/Projects/dotnetschool/dotnet/src/Pencil2.App/Shell/ShellWindow.xaml#L128-L137)):** Cleverly sets `FlowDirection="LeftToRight"` on the outer 3-column shell grid so the navigation rail is physically anchored to the right column (`Column="2"`) on all Windows locales, then restores `FlowDirection="RightToLeft"` inside both the workspace (`Column="0"`) and sidebar (`Column="2"`).

### 2.3 Flagship Screen Craft: `DashboardView` & `StudentProfileView`
- **Dashboard ([`DashboardView.xaml`](file:///D:/Projects/dotnetschool/dotnet/src/Pencil2.App/Dashboard/Views/DashboardView.xaml)):** Demonstrates strong visual hierarchy—combining a prominent school-year context banner ([lines 38-67](file:///D:/Projects/dotnetschool/dotnet/src/Pencil2.App/Dashboard/Views/DashboardView.xaml#L38-L67)), 4 KPI cards with soft semantic icon badges ([lines 70-191](file:///D:/Projects/dotnetschool/dotnet/src/Pencil2.App/Dashboard/Views/DashboardView.xaml#L70-L191)), an interactive school-year pivot (`محور السنوات الدراسية`), and a gender-by-level stacked horizontal bar chart using the dedicated `Pencil.Chart.Primary` (`#5A6ACF`) and `Pencil.Chart.Secondary` (`#D4883A`) tokens.
- **Student Profile ([`StudentProfileView.xaml`](file:///D:/Projects/dotnetschool/dotnet/src/Pencil2.App/StudentProfile/Views/StudentProfileView.xaml) & [`ProfileForms.xaml`](file:///D:/Projects/dotnetschool/dotnet/src/Pencil2.UI/Themes/ProfileForms.xaml)):** Exemplifies [`.impeccable.md`](file:///D:/Projects/dotnetschool/.impeccable.md#L33-L45) principles:
  - **Identity-first header ([lines 32-160](file:///D:/Projects/dotnetschool/dotnet/src/Pencil2.App/StudentProfile/Views/StudentProfileView.xaml#L32-L160)):** Avatar frame, Arabic + French full name, copyable Massar code badge, status badge, and current enrollment strip stay pinned above the scrollable form.
  - **Progressive disclosure ([lines 201-244](file:///D:/Projects/dotnetschool/dotnet/src/Pencil2.App/StudentProfile/Views/StudentProfileView.xaml#L201-L244)):** Uses a clean `TabControl` (`الكل`, `الهوية والتمدرس`, `الأوصياء والاتصال`, `الحالة الصحية والاجتماعية`, `المسار والوثائق`) alongside a sticky dirty-state bar (`توجد تعديلات غير محفوظة في البطاقة`) so administrators never lose track of unsaved edits.

---

## 3. Critical Visual & Token Bugs (Priority P0 / P1)

> [!CAUTION]
> The issues below cause missing backgrounds, invisible borders, or double page headers at runtime because of non-existent resource keys or unstyled XAML containers.

### 3.1 Non-Existent Resource Keys (`Pencil.SurfaceBg` & `Pencil.BorderDefault`) in 6 Views (P0)
Six views reference `{DynamicResource Pencil.SurfaceBg}` and `{DynamicResource Pencil.BorderDefault}`. **Neither key exists** in [`Colors.Light.xaml`](file:///D:/Projects/dotnetschool/dotnet/src/Pencil2.UI/Themes/Colors.Light.xaml) or [`Colors.Dark.xaml`](file:///D:/Projects/dotnetschool/dotnet/src/Pencil2.UI/Themes/Colors.Dark.xaml) (where the canonical keys are `Pencil.Background`, `Pencil.Surface`, and `Pencil.Border`). In WPF, an unresolved `DynamicResource` evaluates to `null`, leaving backgrounds transparent and borders invisible:

| Affected File | Line(s) | Broken Markup | Visual Impact & Fix |
| :--- | :--- | :--- | :--- |
| [`DailyAbsencesView.xaml`](file:///D:/Projects/dotnetschool/dotnet/src/Pencil2.App/Absences/Views/DailyAbsencesView.xaml#L8) | L8, L94, L99 | `Background="{DynamicResource Pencil.SurfaceBg}"` and `BorderBrush="{DynamicResource Pencil.BorderDefault}"` | **Severe:** Every session-slot card (`تتبع الحصص`, lines 93-102) has an invisible border (`BorderBrush=null`) and transparent background (`Background=null`), making the 8 daily period toggles visually float without card boundaries. Replace L8 with `Pencil.Background`, L94 with `Pencil.Border`, and L99 with `Pencil.Surface`. |
| [`CompensationView.xaml`](file:///D:/Projects/dotnetschool/dotnet/src/Pencil2.App/Staff/Views/CompensationView.xaml#L7) | L7 | `Background="{DynamicResource Pencil.SurfaceBg}"` | Root `UserControl` background resolves to `null`. Replace with `{DynamicResource Pencil.Background}`. |
| [`DailyReportView.xaml`](file:///D:/Projects/dotnetschool/dotnet/src/Pencil2.App/Staff/Views/DailyReportView.xaml#L7) | L7 | `Background="{DynamicResource Pencil.SurfaceBg}"` | Root `UserControl` background resolves to `null`. Replace with `{DynamicResource Pencil.Background}`. |
| [`InspectorsView.xaml`](file:///D:/Projects/dotnetschool/dotnet/src/Pencil2.App/Staff/Views/InspectorsView.xaml#L8) | L8 | `Background="{DynamicResource Pencil.SurfaceBg}"` | Root `UserControl` background resolves to `null`. Replace with `{DynamicResource Pencil.Background}`. |
| [`PerformanceView.xaml`](file:///D:/Projects/dotnetschool/dotnet/src/Pencil2.App/Staff/Views/PerformanceView.xaml#L7) | L7 | `Background="{DynamicResource Pencil.SurfaceBg}"` | Root `UserControl` background resolves to `null`. Replace with `{DynamicResource Pencil.Background}`. |
| [`StaffAttendanceView.xaml`](file:///D:/Projects/dotnetschool/dotnet/src/Pencil2.App/Staff/Views/StaffAttendanceView.xaml#L7) | L7 | `Background="{DynamicResource Pencil.SurfaceBg}"` | Root `UserControl` background resolves to `null`. Replace with `{DynamicResource Pencil.Background}`. |

### 3.2 Unstyled Grade Correction Card in `GradesSheetsView.xaml` (P1)
In [`GradesSheetsView.xaml:113-151`](file:///D:/Projects/dotnetschool/dotnet/src/Pencil2.App/Grades/Views/GradesSheetsView.xaml#L113-L151), the historical grade correction editor (`تصحيح نقطة محفوظة`) is wrapped in a raw `<Border>`:
```xml
<Border Grid.Row="1"
        Margin="0,0,0,12"
        Padding="12"
        BorderThickness="1"
        Visibility="{Binding CorrectionEditor, Converter={StaticResource NullToVis}}">
```
Because it omits `Style="{StaticResource Ui.Card}"`, `BorderBrush`, and `Background`, `BorderThickness="1"` renders nothing (border brush is `null`) and the editor blends directly into the page canvas without visual containment or elevation.
- **Fix:** Apply `Style="{StaticResource Ui.Card}"` (or `Background="{DynamicResource Pencil.WarningSoft}" BorderBrush="{DynamicResource Pencil.Warning}"` to highlight that an audited grade correction is in progress).

### 3.3 Nested `PageScaffold` Double Header Inside `TeacherWorkspaceView.xaml` (P1)
In [`TeacherWorkspaceView.xaml:439-441`](file:///D:/Projects/dotnetschool/dotnet/src/Pencil2.App/Teachers/Views/TeacherWorkspaceView.xaml#L439-L441), the third tab (`<TabItem Header="الانتماءات">`) directly hosts `<local:TeacherDetailView DataContext="{Binding Detail}" />`.
- However, [`TeacherDetailView.xaml:11-23`](file:///D:/Projects/dotnetschool/dotnet/src/Pencil2.App/Teachers/Views/TeacherDetailView.xaml#L11-L23) is a full-page view wrapped in its own `<ui:PageScaffold Title="بطاقة الأستاذ" Subtitle="..." Badge="{Binding SchoolYear}">` with a second `"العودة إلى اللائحة"` button and its own teacher summary card ([lines 26-50](file:///D:/Projects/dotnetschool/dotnet/src/Pencil2.App/Teachers/Views/TeacherDetailView.xaml#L26-L50)).
- **Visual Impact:** Switching to the `الانتماءات` tab inside the Teacher Workspace renders a full page header, subtitle, school year badge, back button, and duplicate teacher identity card *inside* the tab body, below `TeacherWorkspaceView`'s own header bar ([lines 19-68](file:///D:/Projects/dotnetschool/dotnet/src/Pencil2.App/Teachers/Views/TeacherWorkspaceView.xaml#L19-L68)).
- **Fix:** Either wrap `TeacherWorkspaceView` itself in `ui:PageScaffold` and extract the affiliations content of `TeacherDetailView` into a reusable sub-view without `PageScaffold`, or hide the inner `PageScaffold` chrome when hosted inside `TeacherWorkspaceView`.

---

## 4. UX, Layout & Design System Drift (Priority P2)

### 4.1 Inconsistent School-Year Context (`PageScaffold.Badge`) Across Academic Views
Per [`.impeccable.md`](file:///D:/Projects/dotnetschool/.impeccable.md#L12) and [`GLOSSARY.md`](file:///D:/Projects/dotnetschool/GLOSSARY.md#L21-L26), the active school year (`سنة الجلسة` / `سنة البيانات`) must remain unmistakable on every operational screen so administrators never edit or print records under the wrong academic year.
- **Current State:** 16 views properly bind `PageScaffold.Badge="{Binding SchoolYear}"` (e.g., [`TeachersView.xaml:12`](file:///D:/Projects/dotnetschool/dotnet/src/Pencil2.App/Teachers/Views/TeachersView.xaml#L12), [`DailyAbsencesView.xaml:13`](file:///D:/Projects/dotnetschool/dotnet/src/Pencil2.App/Absences/Views/DailyAbsencesView.xaml#L13), [`StaffAttendanceView.xaml:12`](file:///D:/Projects/dotnetschool/dotnet/src/Pencil2.App/Staff/Views/StaffAttendanceView.xaml#L12)).
- **Drift:**
  1. **11 academic views omit `Badge` entirely on `ui:PageScaffold`:**
     - [`StudentsListView.xaml:23`](file:///D:/Projects/dotnetschool/dotnet/src/Pencil2.App/Students/Views/StudentsListView.xaml#L23)
     - [`StudentFilesView.xaml:9`](file:///D:/Projects/dotnetschool/dotnet/src/Pencil2.App/StudentFiles/Views/StudentFilesView.xaml#L9)
     - [`StudentMovementsView.xaml:9`](file:///D:/Projects/dotnetschool/dotnet/src/Pencil2.App/StudentMovements/Views/StudentMovementsView.xaml#L9)
     - [`StudentsStatusView.xaml:10`](file:///D:/Projects/dotnetschool/dotnet/src/Pencil2.App/StudentsStatus/Views/StudentsStatusView.xaml#L10)
     - [`AbsencesView.xaml:7`](file:///D:/Projects/dotnetschool/dotnet/src/Pencil2.App/Absences/Views/AbsencesView.xaml#L7), [`AbsenceWeeklyView.xaml:9`](file:///D:/Projects/dotnetschool/dotnet/src/Pencil2.App/Absences/Views/AbsenceWeeklyView.xaml#L9), [`AbsenceAnalyticsView.xaml:10`](file:///D:/Projects/dotnetschool/dotnet/src/Pencil2.App/Absences/Views/AbsenceAnalyticsView.xaml#L10)
     - [`TimetableView.xaml:27`](file:///D:/Projects/dotnetschool/dotnet/src/Pencil2.App/Timetable/Views/TimetableView.xaml#L27), [`TimetableRedistributionView.xaml:14`](file:///D:/Projects/dotnetschool/dotnet/src/Pencil2.App/Timetable/Views/TimetableRedistributionView.xaml#L14)
     - [`ExamsScheduleView.xaml:9`](file:///D:/Projects/dotnetschool/dotnet/src/Pencil2.App/Exams/Views/ExamsScheduleView.xaml#L9), [`ExamsRoomsView.xaml:9`](file:///D:/Projects/dotnetschool/dotnet/src/Pencil2.App/Exams/Views/ExamsRoomsView.xaml#L9)
  2. **Semantic collision in [`GradesSheetsView.xaml:9`](file:///D:/Projects/dotnetschool/dotnet/src/Pencil2.App/Grades/Views/GradesSheetsView.xaml#L9):** Uses `Badge="{Binding Total, StringFormat='المجموع: {0}'}"` for row count instead of `SchoolYear`, whereas [`StudentsListView.xaml:66-70`](file:///D:/Projects/dotnetschool/dotnet/src/Pencil2.App/Students/Views/StudentsListView.xaml#L66-L70) places the total count badge in the filter summary bar.

### 4.2 Raw `TextBox` Filters & Manual Page Number Entry in `GradesSheetsView` and `AbsencesView`
Compare the filter ergonomics of [`StudentsListView.xaml:29-62`](file:///D:/Projects/dotnetschool/dotnet/src/Pencil2.App/Students/Views/StudentsListView.xaml#L29-L62) (structured 6-column `Grid` with `ComboBox` selectors for Cycle, Level, and Class + `ui:PagerControl` at the bottom) against [`GradesSheetsView.xaml:60-90`](file:///D:/Projects/dotnetschool/dotnet/src/Pencil2.App/Grades/Views/GradesSheetsView.xaml#L60-L90) and [`AbsencesView.xaml:19-33`](file:///D:/Projects/dotnetschool/dotnet/src/Pencil2.App/Absences/Views/AbsencesView.xaml#L19-L33):
- In [`GradesSheetsView.xaml:60-85`](file:///D:/Projects/dotnetschool/dotnet/src/Pencil2.App/Grades/Views/GradesSheetsView.xaml#L60-L85), the user must **type raw text** into 6 separate `TextBox` controls for `السنة الدراسية`, `السلك`, `القسم`, `المادة`, `الدورة`, and even **type the page number into a `TextBox` (`الصفحة`, line 83)** instead of selecting from `ComboBox` lookups and using [`ui:PagerControl`](file:///D:/Projects/dotnetschool/dotnet/src/Pencil2.UI/Controls/PagerControl.cs).
- In [`AbsencesView.xaml:19-26`](file:///D:/Projects/dotnetschool/dotnet/src/Pencil2.App/Absences/Views/AbsencesView.xaml#L19-L26), `السلك`, `القسم`, and `التلميذ` are bare `TextBox` controls with **no labels at all** (`<TextBox Width="120" Margin="0,0,8,0" Text="{Binding CycleCode}" />`), forcing the user to guess what each empty box filters.
- **UX Psychology Impact ([`ux-psychology.md`](file:///D:/Projects/dotnetschool/skills/frontend-design/references/ux-psychology.md)):** Violates **Recognition over Recall** and **Error Prevention (Poka-Yoke)**. Requiring staff to type exact cycle codes (`COLL` / `QUAL`) or class names by hand invites empty queries and cognitive friction.

### 4.3 `TeacherWorkspaceView` Form Alignment & Input Type Mismatches
In [`TeacherWorkspaceView.xaml`](file:///D:/Projects/dotnetschool/dotnet/src/Pencil2.App/Teachers/Views/TeacherWorkspaceView.xaml):
1. **Ragged `WrapPanel` Field Widths ([lines 146-273](file:///D:/Projects/dotnetschool/dotnet/src/Pencil2.App/Teachers/Views/TeacherWorkspaceView.xaml#L146-L273)):** The `الورقة الشخصية` form uses `WrapPanel` containers where child `FormField` items mix arbitrary pixel widths (`Width="150"`, `Width="160"`, `Width="180"`, `Width="190"`, `Width="200"`, `Width="220"`, `Width="260"`). When the window resizes, fields wrap at uneven horizontal offsets, breaking vertical column alignment.
   - **Contrast with `StudentProfileView`:** [`ProfileForms.xaml:6-17`](file:///D:/Projects/dotnetschool/dotnet/src/Pencil2.UI/Themes/ProfileForms.xaml#L6-L17) and [`StudentProfileView.xaml:269-310`](file:///D:/Projects/dotnetschool/dotnet/src/Pencil2.App/StudentProfile/Views/StudentProfileView.xaml#L269-L310) use a disciplined 2-column proportional `Grid` (`Width="*"`, `Width="16"` spacer, `Width="*"`) so labels and inputs align cleanly across every section.
2. **Plain `TextBox` for Dates & Booleans:**
   - `تاريخ التعيين بالمؤسسة` ([line 150](file:///D:/Projects/dotnetschool/dotnet/src/Pencil2.App/Teachers/Views/TeacherWorkspaceView.xaml#L150)) and service history `من` / `إلى` ([lines 317-318](file:///D:/Projects/dotnetschool/dotnet/src/Pencil2.App/Teachers/Views/TeacherWorkspaceView.xaml#L317-L318)) use plain `TextBox` controls instead of `DatePicker` (which is already styled in [`Controls.Inputs.xaml:210-221`](file:///D:/Projects/dotnetschool/dotnet/src/Pencil2.UI/Themes/Controls.Inputs.xaml#L210-L221)), without LTR flow direction or format hints.

### 4.4 Hardcoded C# Colors Bypassing Theme Tokens
While XAML files have zero hardcoded hex values outside the theme dictionaries, our C# scan identified three places where presentation colors are hardcoded in C#:
1. **Timetable Subject Palette ([`TimetableGridModel.cs:263-265, 797-859`](file:///D:/Projects/dotnetschool/dotnet/src/Pencil2.App/Timetable/Models/TimetableGridModel.cs#L797-L859)):**
   - Hardcodes 12 light-mode pastel hex pairs (`#FFF3CD`/`#664D03`, `#CFE2FF`/`#084298`, `#E2D9F3`/`#432874`, etc.) and converts them via [`HexToBrushConverter.cs`](file:///D:/Projects/dotnetschool/dotnet/src/Pencil2.App/Timetable/Views/HexToBrushConverter.cs).
   - While readable in Light mode, these bright pastel fills (`#FFF3CD`, `#D1E7DD`) do not adapt when the user switches to **Dark mode**, creating high-glare pastel blocks inside the dark `WeeklyTimetableGrid` ([`WeeklyTimetableGrid.xaml:113-116`](file:///D:/Projects/dotnetschool/dotnet/src/Pencil2.App/Timetable/Views/WeeklyTimetableGrid.xaml#L113-L116)).
2. **Legacy FlowDocument Print Builders ([`TeacherDocumentPrintService.cs:299, 347, 378, 437`](file:///D:/Projects/dotnetschool/dotnet/src/Pencil2.App/Teachers/Documents/TeacherDocumentPrintService.cs#L299-L437) & [`TimetablePrintDocumentBuilder.cs:76-254`](file:///D:/Projects/dotnetschool/dotnet/src/Pencil2.App/Timetable/Views/TimetablePrintDocumentBuilder.cs#L76-L254)):**
   - Use raw `Brushes.Gray`, `Brushes.DimGray`, `Brushes.LightGray`, and `Color.FromRgb(...)` instead of the print token dictionary defined in [`Colors.Light.xaml:69-74`](file:///D:/Projects/dotnetschool/dotnet/src/Pencil2.UI/Themes/Colors.Light.xaml#L69-L74) (`Pencil.Print.Paper`, `Pencil.Print.Ink`, `Pencil.Print.Muted`, `Pencil.Print.Border`, `Pencil.Print.HeaderBand`).
3. **Import Center Sample Preview ([`ImportCenterViewModel.cs:622-624`](file:///D:/Projects/dotnetschool/dotnet/src/Pencil2.App/ImportCenter/ViewModels/ImportCenterViewModel.cs#L622-L624)):**
   - Uses `Brushes.Black` and `Brushes.Gray` directly in the C# FlowDocument preview builder, which becomes unreadable if a `FlowDocumentScrollViewer` inherits a dark surface background.

### 4.5 Misleading Static Status Footer in `ShellWindow.xaml`
In [`ShellWindow.xaml:190-211`](file:///D:/Projects/dotnetschool/dotnet/src/Pencil2.App/Shell/ShellWindow.xaml#L190-L211), the bottom of the right-hand navigation rail displays a static card:
```xml
<TextBlock Text="حالة النظام: متصل" Style="{StaticResource Ui.Text.BodyStrong}" FontSize="{StaticResource Pencil.FontSizeCaption}" />
...
<Border Grid.Column="2" Background="{DynamicResource Pencil.SuccessSoft}" CornerRadius="{DynamicResource Pencil.RadiusSm}" Padding="6,2">
  <TextBlock Text="100%" FontSize="{StaticResource Pencil.FontSizeCaption}" FontWeight="Bold" Foreground="{DynamicResource Pencil.Success}" />
</Border>
```
- **Issue:** Pencil2 is an **offline-first local SQLite desktop application**. Displaying a hardcoded `"حالة النظام: متصل"` ("System status: Connected") and `"100%"` badge is decorative filler (violating [`.impeccable.md`](file:///D:/Projects/dotnetschool/.impeccable.md#L12): *"Low visual noise: every border, badge, and color must earn its place"*).
- **Fix:** Replace this static widget with genuinely useful local administrative context—such as the **last backup timestamp / backup health status** or **database lock/encryption status**—or remove it to give the navigation `ScrollViewer` more vertical breathing room.

---

## 5. Print & Official Document Output Assessment

We audited [`PdfDocumentTheme.cs`](file:///D:/Projects/dotnetschool/dotnet/src/Pencil2.App/Common/Documents/PdfDocumentTheme.cs), [`TeacherDocumentPdf.cs`](file:///D:/Projects/dotnetschool/dotnet/src/Pencil2.App/Teachers/Documents/TeacherDocumentPdf.cs), [`PdfPreviewView.xaml`](file:///D:/Projects/dotnetschool/dotnet/src/Pencil2.App/Common/Documents/PdfPreviewView.xaml), and [`TeacherDocumentPrintService.cs`](file:///D:/Projects/dotnetschool/dotnet/src/Pencil2.App/Teachers/Documents/TeacherDocumentPrintService.cs) against the document design rules in [`.impeccable.md`](file:///D:/Projects/dotnetschool/.impeccable.md#L64-L82):

1. **Strict Theme Decoupling (Pass):** [`PdfDocumentTheme.cs:109-111`](file:///D:/Projects/dotnetschool/dotnet/src/Pencil2.App/Common/Documents/PdfDocumentTheme.cs#L109-L111) explicitly forces `page.PageColor(Colors.White)`, `page.ContentFromRightToLeft()`, and `Colors.Black` text in `IBM Plex Sans Arabic`, while [`PdfPreviewView.xaml:96-107`](file:///D:/Projects/dotnetschool/dotnet/src/Pencil2.App/Common/Documents/PdfPreviewView.xaml#L96-L107) renders each rasterized page on a white `<Border Background="White" BorderBrush="{DynamicResource Pencil.Print.Border}">` canvas regardless of whether the app shell is in Dark mode.
2. **Two-Page A4 Teacher Personal Form (`الورقة الشخصية`) (Pass with minor polish):**
   - [`TeacherDocumentPdf.cs:174-268`](file:///D:/Projects/dotnetschool/dotnet/src/Pencil2.App/Teachers/Documents/TeacherDocumentPdf.cs#L174-L268) cleanly splits Page 1 (identity, personal info, professional status, qualifications, family/evaluation, contact) and Page 2 (`PageBreak()` at [line 235](file:///D:/Projects/dotnetschool/dotnet/src/Pencil2.App/Teachers/Documents/TeacherDocumentPdf.cs#L235): service history, teaching sections, workload summary with legal disclaimer, institution pedagogical structure by `سنة الوثيقة`, weekly timetable grid, and 3-column signature block).
   - **Opportunity:** When a teacher has a long `ServiceHistory` or many `TeachingRows`, Page 2 of `الورقة الشخصية` can spill onto a 3rd page because all 5 tables + signature block are stacked vertically. Wrapping Page 2's compact tables (`لائحة الخدمات` and `البنية التربوية للمؤسسة`) in a side-by-side 2-column row when row counts are small—or tightening vertical table cell padding from `3pt` to `2pt` on Page 2—will guarantee strict two-page A4 containment.

---

## 6. Frontend-Design Elevation Opportunities (Priority P3)

Based on the `$frontend-design` skill references ([`color-system.md`](file:///D:/Projects/dotnetschool/skills/frontend-design/references/color-system.md), [`typography-system.md`](file:///D:/Projects/dotnetschool/skills/frontend-design/references/typography-system.md), [`decision-trees.md`](file:///D:/Projects/dotnetschool/skills/frontend-design/references/decision-trees.md)):

1. **Startup & Authentication Window Identity ([`LoginWindow.xaml`](file:///D:/Projects/dotnetschool/dotnet/src/Pencil2.App/Startup/LoginWindow.xaml), [`UnlockWindow.xaml`](file:///D:/Projects/dotnetschool/dotnet/src/Pencil2.App/Startup/UnlockWindow.xaml), [`SetupWindow.xaml`](file:///D:/Projects/dotnetschool/dotnet/src/Pencil2.App/Startup/SetupWindow.xaml)):**
   - Currently, `LoginWindow` (`Width="420" Height="420"`) and `UnlockWindow` (`Width="420" Height="340"`) are plain system chrome windows containing a single flat `Ui.Card`.
   - **Recommendation:** Add the Pencil2 institutional emblem (`&#xE7BE;` `Education` icon in a `Pencil.PrimarySoft` 40×40 rounded badge, matching [`ShellWindow.xaml:152-158`](file:///D:/Projects/dotnetschool/dotnet/src/Pencil2.App/Shell/ShellWindow.xaml#L152-L158)) above the title in `LoginWindow`, `UnlockWindow`, and `SetupWindow`, and bind `FocusManager.FocusedElement` to the first input box so administrators can immediately type their password/username upon launch without clicking.
2. **Dark-Mode Timetable Cell Palette Tokens (`Pencil.Timetable.Slot1..12`):**
   - Move the 12 hardcoded hex pairs out of [`TimetableGridModel.cs:797-859`](file:///D:/Projects/dotnetschool/dotnet/src/Pencil2.App/Timetable/Models/TimetableGridModel.cs#L797-L859) into [`Colors.Light.xaml`](file:///D:/Projects/dotnetschool/dotnet/src/Pencil2.UI/Themes/Colors.Light.xaml) and [`Colors.Dark.xaml`](file:///D:/Projects/dotnetschool/dotnet/src/Pencil2.UI/Themes/Colors.Dark.xaml) (using muted, deeper hues in Dark mode at 18–25% lightness with light text) so the weekly timetable grid looks native in Dark mode while keeping high-contrast light colors for print.
3. **Tabular Numerals (`FontNumeralAlignment="Tabular"`) on Numeric DataGrid Styles:**
   - In [`Controls.Data.xaml:299-304`](file:///D:/Projects/dotnetschool/dotnet/src/Pencil2.UI/Themes/Controls.Data.xaml#L299-L304), add `<Setter Property="Typography.NumeralAlignment" Value="Tabular" />` to `Ui.Cell.Number` and `Ui.Text.Metric` ([`Typography.xaml:41-47`](file:///D:/Projects/dotnetschool/dotnet/src/Pencil2.UI/Themes/Typography.xaml#L41-L47)) so vertical columns of grades, hours, and counts align digit-for-digit.

---

## 7. Prioritized Remediation Roadmap

| Priority | Item | Target Files | Effort |
| :---: | :--- | :--- | :---: |
| **P0** | Replace non-existent `Pencil.SurfaceBg` and `Pencil.BorderDefault` keys with `Pencil.Background`, `Pencil.Surface`, and `Pencil.Border`. | [`DailyAbsencesView.xaml:8,94,99`](file:///D:/Projects/dotnetschool/dotnet/src/Pencil2.App/Absences/Views/DailyAbsencesView.xaml#L8-L99), [`CompensationView.xaml:7`](file:///D:/Projects/dotnetschool/dotnet/src/Pencil2.App/Staff/Views/CompensationView.xaml#L7), [`DailyReportView.xaml:7`](file:///D:/Projects/dotnetschool/dotnet/src/Pencil2.App/Staff/Views/DailyReportView.xaml#L7), [`InspectorsView.xaml:8`](file:///D:/Projects/dotnetschool/dotnet/src/Pencil2.App/Staff/Views/InspectorsView.xaml#L8), [`PerformanceView.xaml:7`](file:///D:/Projects/dotnetschool/dotnet/src/Pencil2.App/Staff/Views/PerformanceView.xaml#L7), [`StaffAttendanceView.xaml:7`](file:///D:/Projects/dotnetschool/dotnet/src/Pencil2.App/Staff/Views/StaffAttendanceView.xaml#L7) | **S** (15 min) |
| **P1** | Style the `CorrectionEditor` container in `GradesSheetsView` with `Style="{StaticResource Ui.Card}"`. | [`GradesSheetsView.xaml:113-118`](file:///D:/Projects/dotnetschool/dotnet/src/Pencil2.App/Grades/Views/GradesSheetsView.xaml#L113-L118) | **XS** (5 min) |
| **P1** | Eliminate the double `PageScaffold` header when `TeacherDetailView` is hosted inside `TeacherWorkspaceView`'s `الانتماءات` tab, and convert `TeacherWorkspaceView`'s top header to `ui:PageScaffold`. | [`TeacherWorkspaceView.xaml:19-68, 439-441`](file:///D:/Projects/dotnetschool/dotnet/src/Pencil2.App/Teachers/Views/TeacherWorkspaceView.xaml#L19-L68), [`TeacherDetailView.xaml:11-50`](file:///D:/Projects/dotnetschool/dotnet/src/Pencil2.App/Teachers/Views/TeacherDetailView.xaml#L11-L50) | **M** (1 hr) |
| **P2** | Add `Badge="{Binding SchoolYear}"` to all academic `ui:PageScaffold` headers and move `GradesSheetsView`'s row-count badge into the filter bar. | [`StudentsListView.xaml:23`](file:///D:/Projects/dotnetschool/dotnet/src/Pencil2.App/Students/Views/StudentsListView.xaml#L23), [`TimetableView.xaml:27`](file:///D:/Projects/dotnetschool/dotnet/src/Pencil2.App/Timetable/Views/TimetableView.xaml#L27), [`AbsencesView.xaml:7`](file:///D:/Projects/dotnetschool/dotnet/src/Pencil2.App/Absences/Views/AbsencesView.xaml#L7), [`GradesSheetsView.xaml:9`](file:///D:/Projects/dotnetschool/dotnet/src/Pencil2.App/Grades/Views/GradesSheetsView.xaml#L9), + 8 other views | **S** (30 min) |
| **P2** | Upgrade `GradesSheetsView` and `AbsencesView` filter bars from raw `TextBox` inputs to labeled `ComboBox` selectors and replace the manual page-number `TextBox` with `ui:PagerControl`. | [`GradesSheetsView.xaml:60-90`](file:///D:/Projects/dotnetschool/dotnet/src/Pencil2.App/Grades/Views/GradesSheetsView.xaml#L60-L90), [`AbsencesView.xaml:19-33`](file:///D:/Projects/dotnetschool/dotnet/src/Pencil2.App/Absences/Views/AbsencesView.xaml#L19-L33) | **M** (1–2 hrs) |
| **P2** | Refactor `TeacherWorkspaceView` `الورقة الشخصية` sections from fixed-width `WrapPanel`s to 2-column/3-column proportional `Grid`s (`Profile.FieldBlock` pattern) and use `DatePicker` / LTR numeric inputs. | [`TeacherWorkspaceView.xaml:144-273, 313-325`](file:///D:/Projects/dotnetschool/dotnet/src/Pencil2.App/Teachers/Views/TeacherWorkspaceView.xaml#L144-L273) | **M** (1–2 hrs) |
| **P3** | Move timetable subject palette hex codes into `Colors.Light.xaml` / `Colors.Dark.xaml`, add tabular numeral alignment to `Ui.Cell.Number`, and replace the static `"100% / متصل"` sidebar footer with meaningful local state. | [`TimetableGridModel.cs:797-859`](file:///D:/Projects/dotnetschool/dotnet/src/Pencil2.App/Timetable/Models/TimetableGridModel.cs#L797-L859), [`Controls.Data.xaml:299`](file:///D:/Projects/dotnetschool/dotnet/src/Pencil2.UI/Themes/Controls.Data.xaml#L299), [`ShellWindow.xaml:190-211`](file:///D:/Projects/dotnetschool/dotnet/src/Pencil2.App/Shell/ShellWindow.xaml#L190-L211) | **M** (1–2 hrs) |
