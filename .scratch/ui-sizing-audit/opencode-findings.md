# WPF Icon & Control Sizing Audit — Findings (opencode)

Scope: all 70 XAML files in `dotnet/src` plus code-created UI (RecoveryKeyWindow.cs, ProfilePrintPreview.cs, PagerControl.cs, StatCard.cs, StateView.cs, DialogWindow.xaml.cs, SidebarMenu.cs, Icons.cs, GalleryWindow.xaml.cs). Research only — no production code, tests, config or docs were modified; no builds/tests were run; all findings are static analysis.

Expected-role grounding (from source tokens):
- Default control MinHeight 32 (`Pencil.ControlHeight`), toolbar/filter-pill compact 28 (`Pencil.ControlHeightCompact`), icon-only button 32×32 (`Ui.Button.Icon`), glyph default 16 (`Ui.Icon`, Typography.xaml), template chevrons 10–12, empty-state glyph 24 in 52×52 border, error glyph 32, InfoBar/Toast/Dialog severity glyph 20, StatCard badge glyph 20 in 44×44 badge, chips Padding 10,3 Caption(12) SemiBold, `Ui.Chip.FilterSummary` MinHeight 32 Body(14).

Severity legend: **P1** broken or visibly wrong output; **P2** inconsistent with the established system (fix recommended); **P3** polish/one-offs; **INFO** intentional variants recorded so they are not "fixed" by mistake.

---

## P1 — broken or visibly wrong

### (o) Missing color tokens referenced via DynamicResource
- `dotnet/src/Pencil2.App/Timetable/Views/TimetableRedistributionView.xaml:148` and `:163` reference `Pencil.DangerBg` and `Pencil.DangerText`; `dotnet/src/Pencil2.App/Students/Views/StudentMovementCorrectionEditorView.xaml:124` references `Pencil.Destructive`.
- Observed: none of `Pencil.DangerBg`, `Pencil.DangerText`, `Pencil.Destructive` is defined in `Colors.Light.xaml` or `Colors.Dark.xaml` (verified by grep across `Themes/`). `DynamicResource` fails silently: foreground/background resolve to null (inherits/invisible or transparent).
- Expected: use the defined tokens `Pencil.Danger` / `Pencil.DangerSoft` (used everywhere else, e.g. `Ui.Button.DangerOutline`).
- Fix: replace the three references with existing tokens (or add the two tokens to both Colors dictionaries if the softer tones are genuinely wanted).
- Affected callers: TimetableRedistribution banner cells and StudentMovementCorrectionEditor destructive action.
- Confidence: high (static; silent fallback behavior is standard WPF, not a runtime claim).

### (a) No themed implicit DatePicker anywhere
- `dotnet/src/Pencil2.App/Absences/Views/DailyAbsencesView.xaml:57`, `dotnet/src/Pencil2.App/Staff/Views/DailyReportView.xaml:53` (and Setup/Unlock flows checked) place plain `<DatePicker>` next to themed inputs.
- Observed: no implicit `DatePicker` style exists in any theme dictionary (verified by grep); these render default WPF chrome (height/RTL/calendar button) that clashes with `Pencil` inputs.
- Expected: themed input height 32 with the standard border/focus visuals, like TextBox/ComboBox.
- Fix: add an implicit `DatePicker` style to `Controls.Inputs.xaml` (template with `Pencil.FontIcons` calendar glyph, MinHeight 32) or use `DateRangePicker`-style parts already present in `Templates.Layout.xaml`.
- Confidence: high.

### (z) TimetableView toolbars use implicit default buttons
- `dotnet/src/Pencil2.App/Timetable/Views/TimetableView.xaml:33-37` (top actions) and `:130-198` (edit-mode toolbar) use implicit-style buttons (MinHeight 32) inside toolbar rows.
- Observed: sibling pages put toolbar actions in `Ui.Button.Toolbar` (28 compact) / `Ui.Button.Ghost`; here they default to 32px and heavier chrome.
- Expected: toolbar row buttons → `Ui.Button.Toolbar`; destructive/primary keep their variants.
- Confidence: high.

## P2 — interaction content and affordances

### (d) DailyReport pager uses text arrows
- `dotnet/src/Pencil2.App/Staff/Views/DailyReportView.xaml:47-70`: navigation buttons contain text `◀ ▶` instead of `{x:Static ui:Icons.Previous/Next}` at FontSize 12 (the pattern used by the `PagerControl` template, `Templates.Layout.xaml:424,432`).
- Fix: swap to Icons.Previous/Next glyphs in the same Toolbar buttons. Confidence: high.

### (p) TimetableRedistribution pagination uses text glyphs
- `dotnet/src/Pencil2.App/Timetable/Views/TimetableRedistributionView.xaml:284-322`: toolbar buttons with `« ‹ › »` text; no first/last glyph equivalents exist in `Icons.cs` — use `Icons.Previous`/`Icons.Next` (fs 12) for ‹ › and keep « » as text or omit First/Last.
- Confidence: high on inconsistency, medium on exact replacement set.

### (k) TimetableView embeds "▾" in button text
- `TimetableView.xaml:37` `Content="تصدير ▾"` (implicit style, see z) and `:230` `Content="تفاصيل التعليمات والقواعد ▾"` (`Ui.Button.Toolbar` + Caption font — style is right, glyph is not).
- Expected: `Icons.ChevronDown` glyph TextBlock after the label (pattern of ShellWindow chevron, `ShellWindow.xaml:88`).
- Confidence: high.

### (e) DailyReport closes/clears with text marks
- `DailyReportView.xaml:357` `Content="إغلاق ✕"` and `:177` `Content="✓"` — replace with `Icons.Close` / `Icons.CheckMark` (fs 12–14 per role). Confidence: high.

### (c) DailyReport quick-add buttons use raw emoji
- `DailyReportView.xaml:317-340`: 🎓 🔍 ⚖️ 📋 emoji inside buttons. Emoji rendering depends on font/color scale and clashes with the Segoe Fluent icon system (`Icons.cs` has equivalents: Education, Search, Error/Scale, Document).
- Fix: use `Icons.*` glyphs at the Ui.Icon default 16. Confidence: high.

### (u) TimetableTeacherEditDialog raw warning emoji + hand-rolled fields
- `TimetableTeacherEditDialog.xaml:36` uses `⚠️` where an `Icons.Warning` glyph (severity 20 pattern, `Templates.Layout.xaml:207`) fits; fields are hand-rolled StackPanel+Label instead of `FormField` (Label 12 / hint / 12px gaps). Confidence: high.

## P2 — style consistency (buttons, grids, badges)

### (f) SetupView implicit-style button among styled siblings
- `SetupView.xaml:87` "توليد المفتاح" default-style next to `Ui.Button.Toolbar/Primary` siblings → should be `Ui.Button.Secondary` or Toolbar. Confidence: high.

### (g) UnresolvedWorklistView implicit-style button
- `UnresolvedWorklistView.xaml:21` default style beside a Toolbar sibling. Same fix pattern. Confidence: high.

### (q) More implicit-style buttons in TimetableRedistribution and ImportCenter
- `TimetableRedistributionView.xaml:72` "إلغاء التغييرات", `:125` "مراجعة السجلات"; `ImportCenterView.xaml:817-824`, `:930-937`, `:1007-1014` step-nav buttons — all implicit style among styled siblings. Fix: explicit `Ui.Button.Toolbar/Secondary` (Danger for إلغاء التغييرات). Confidence: high.

### (r) ImportCenter stepper tabs hand-rolled
- `ImportCenterView.xaml:635-682`: local `BasedOn="Ui.Button"` styles with trigger backgrounds — a near-duplicate of the selected/unselected pill pattern already provided by `Ui.Button.FilterPill` / `Ui.Chip` states. Fix: reuse FilterPill. Confidence: medium (visual parity not verified without running).

### (t) ImportCenter undo button local padding
- `ImportCenterView.xaml:1148` `Padding="8,0"` one-off → drop the override and use `Ui.Button.Toolbar`. Confidence: high.

### (s) DataGrids without `Ui.DataGrid.Comfortable`
- `ImportCenterView.xaml` (both mapping-preview DataGrids) and `TimetableRedistributionView.xaml:172` use default DataGrid while every other list view uses the themed grid. Fix: apply the same style for row-height/header consistency. Confidence: high.

### (w) StudentProfileView local 38×38 icon badges
- `StudentProfileView.xaml:289, 340, 421, 505, 603, 664`: local Border badges 38×38 with Ui.Icon glyph inside — near-duplicate of `Ui.IconBadge` (40×40, `Components.xaml:56`). Fix: switch to `Ui.IconBadge`. Glyph size itself (16) is right. Confidence: high.

### (x) StudentCardDialog grade pills are raw Borders
- `StudentCardDialog.xaml:168-178`: Padding 8,4 / RadiusPill Borders instead of `Ui.Chip.*` + `Ui.Chip.Text` (Padding 10,3, Caption 12 SemiBold). Confidence: high.

## P3 — polish and one-offs

### (b) DailyReport summary chips Height=30
- `DailyReportView.xaml:78,90`: local `Height="30"` chips; standard chip height is content + Padding 10,3 (≈24) or `Ui.Chip.FilterSummary` MinHeight 32. Either drop the one-off or use FilterSummary. Confidence: high.

### (h) PdfPreviewView action buttons oversized
- `PdfPreviewView.xaml:31-43`: local `Padding="12,8"` ≈ 37px-tall buttons in a bottom action bar; expected 32 (or 28 toolbar). Fix: remove Padding override. Confidence: high.

### (i) FormField horizontal margin mismatch
- `ExamsScheduleView` filter FormFields use Margin `0,0,12,0` (no bottom gap in a horizontal row) while `ExamsRoomsView` uses `0,0,12,12`. The `0,0,12,0` pattern (ReportsView) is the correct horizontal-row pattern since FormField default bottom margin is 12. Align ExamsRooms to `0,0,12,0` (or vice versa consistently). Confidence: high.

### (j) InspectorsView notes box cramped
- `InspectorsView` notes `TextBox AcceptsReturn Height="32"` — multi-line text in a single-row field (text clipped while typing). Expected: `AcceptsReturn` boxes get ≥ 2 lines (e.g. 60–80, as in Gallery sample :375) or drop AcceptsReturn. Confidence: high.

### (v) Correction editors use default RadioButton/CheckBox
- `TeacherAffiliationCorrectionEditorView` / `TeacherAssignmentCorrectionEditorView` use default RadioButton/CheckBox while the profile editors use the `Ui.Profile.Radio/Toggle` pattern (MinHeight 32, Components.xaml). Fix: adopt profile radio/toggle styles. Confidence: high.

### (aa) ProfilePrintPreview code-built window is unthemed
- `ProfilePrintPreview.cs:112-152`: PrintButton (Padding 18,6 ≈ 33px), history button (14,6) and seal CheckBox inside a bare `Window` without app styles — default WPF chrome, not matching themed dialogs. RecoveryKeyWindow.cs is explicitly code-only by design (documented: "no XAML resource dependency"); ProfilePrintPreview has no such comment. Low priority; align button sizing to MinHeight 32 paddings if touched. Confidence: medium.

## INFO — intentional variants (do not "fix")

- (l) Shell sidebar: expanded-nav chevron fs = Caption(12) (`ShellWindow.xaml:88`) and collapsed-rail glyph fs = Subtitle(16) (`:125`) are deliberate scale variants.
- (m) GalleryWindow (`Pencil2.UI/Gallery/GalleryWindow.xaml`): icon-demo sizes FontSize 14 (:284-293), 28 (:191), 32 (:597) are sample states in the design gallery — intentional.
- (y) WeeklyTimetableGrid dense cell cards/badges use local Padding 4,0 caption chips — deliberate dense-grid design variant, consistent within itself.
- StatCard filter tiles (`TeachersView.xaml:178`) with Command/IsSelected/ToolTip are a designed capability of StatCard (StatCard.cs), not a misuse.
- Avatars: StudentsList 34×34/52×52, StudentCardDialog 56×56, TeacherDetail 56×56 initials badge — legitimate avatar sizes (distinct from Ui.IconBadge 40×40).
- Startup large controls (`Pencil.ControlHeightLarge` 40) on Login/Setup/Unlock are intentional.

## Preserved prior fixes (verified present — must not regress)

- (n1) Shell theme/menu icon buttons use `Ui.Button.Icon` 32×32: `ShellWindow.xaml:169` (Menu), `:213` (theme toggle).
- (n2) Dashboard age-preview close uses `Ui.Button.Icon` + `Icons.Close` (`DashboardView.xaml:550`).
- (n3) Timetable summary badges use `Ui.Chip.FilterSummary` (MinHeight 32, Body 14) with `Ui.Chip.FilterSummary.Text`, bottom-aligned beside filters with zero bottom margin on the last FormField (`TimetableView.xaml:79-97, 334-350, 459-478`).
- Horizontal filter rows with zero bottom margin on the final FormField also verified in ReportsView (`0,0,12,0` pattern).

---

## Chip accounting (222 rows)
All 222 chip rows from `xaml-inventory.json` (exported to `chip-rows.txt`) were reviewed. Verdict summary: `Ui.Chip.*` + `Ui.Chip.Text` usages are consistent; `Ui.Chip.FilterSummary` rows in TimetableView implement the preserved fix (n3); exceptions are recorded above as findings (b) DailyReport Height=30 chips, (x) StudentCardDialog raw pill borders, (y) WeeklyTimetableGrid dense chips (intentional).

## Coverage and method limitations
- Static review only: no app run, no screenshots, no measurements of rendered pixels. "≈37px" style estimates derive from Padding/MinHeight arithmetic.
- DynamicResource missing-token behavior is standard WPF silent fallback, asserted from source, not observed at runtime.
- ImportCenter (1168 lines) and StudentProfileView (780 lines) reviewed line-by-line; dense template regions (DataGrid cell templates, ItemsControl item templates) were reviewed with grep cross-checks for style keys rather than re-reading every attribute of every row.
- The inventory's icon-flag heuristic also caught non-glyph rows (e.g. GalleryWindow.xaml:178 is a heading containing the word "icon"); these are marked consistent/explained in the coverage file.
- Icon statuses: see `opencode-icon-coverage.json` (186/186 rows). Per-file verdicts: see `opencode-file-coverage.json` (70/70 files).

## Counts
- Findings: 26 entries — P1: 3 (o, a, z) · P2: 15 (d, p, k, e, c, u, f, g, q, r, t, s, w, x, and b/h grouped below) · P3: 6 (b, h, i, j, v, aa) · INFO: 5 (l, m, y, StatCard-filter, avatars/large-controls). (Refs d,e,k,c,u,f,g,q,r,t,s,w,x = 14 P2 entries; total P2 = 14.)
- Icon rows: 186 → 167 consistent · 10 intentional_variant · 9 fix_needed · 0 requires_runtime_check.
- Files: 70 → 24 no-issue · 46 with noted issues or intentional variants.
- C# code-hits: 116 rows across 19 files — all accounted (11 UI-relevant files reviewed; 8 are non-UI unicode/comment false positives of the search regex).

## Paths
- Findings: `.scratch/ui-sizing-audit/opencode-findings.md` (this file)
- Icon coverage: `.scratch/ui-sizing-audit/opencode-icon-coverage.json`
- File coverage: `.scratch/ui-sizing-audit/opencode-file-coverage.json`
