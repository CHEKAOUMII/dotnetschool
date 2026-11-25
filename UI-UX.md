# Pencil2 (`dotnetschool`) — UI/UX Architecture & Agent-Ready Behavior Roadmap

- **Date:** 2026-11-18
- **Last Re-audited:** 2026-11-18 (against the current working tree; not a runtime usability sign-off)
- **Status:** Active Reference & Implementation Plan
- **Target Stack:** Native Windows WPF (`.NET` — `Pencil2.UI`, `Pencil2.App`, `.uitest`) + QuestPDF / FlowDocument Print Pipeline
- **Design References:** [`.impeccable.md`](.impeccable.md), [`GLOSSARY.md`](GLOSSARY.md), [`dotnet/docs/ui/ux-rules.md`](dotnet/docs/ui/ux-rules.md), [`dotnet/docs/ui/design-system.md`](dotnet/docs/ui/design-system.md), [`frontend-design-review-2026-11-16.md`](frontend-design-review-2026-11-16.md), [`docs/reviews/student-profile-ui-ux-2026-11-08.md`](docs/reviews/student-profile-ui-ux-2026-11-08.md)
- **External Architectural Inspiration:** [UI SDK (`vercel-labs/ui`)](https://github.com/vercel-labs/ui) ([ui-sdk.dev](https://ui-sdk.dev/))

---

## 1. Purpose & Architectural Stance

[`vercel-labs/ui`](https://github.com/vercel-labs/ui) (`@ui-sdk/core`) is a TypeScript/DOM library of headless UI behaviors and semantic agent bridges for web frameworks (React, Vue, Svelte, Solid, Web Components).

**Decision: Do not add `@ui-sdk/*` or use a browser runtime for the application UI.**
Pencil2 is an offline-first, Arabic Right-to-Left (RTL) Windows WPF desktop application ([`Pencil2.App.csproj`](dotnet/src/Pencil2.App/Pencil2.App.csproj), [`Pencil2.UI.csproj`](dotnet/src/Pencil2.UI/Pencil2.UI.csproj)) with strict institutional print output. The existing WebView2 dependency remains intentionally confined to the isolated PDF-preview surface; it is not a UI composition layer. Introducing web-rendered application controls would hurt startup latency, complicate single-machine offline deployment, fracture RTL typography, and duplicate capabilities WPF and `Pencil2.UI` already provide natively.

**What we adopt instead:** We translate `vercel-labs/ui`'s three strongest architectural ideas directly into native C#/WPF and repo tooling:
1. **Composable Interaction Behaviors over ad-hoc view code:** Reusable attached behaviors and headless helpers for 2D grid navigation, range selection, focus recovery, and bilingual Arabic/French fuzzy typeahead.
2. **Agent-First Design System Guardrails:** Compact, authoritative skill docs + static XAML/RTL contract tests so coding agents compose `Pencil2.UI` controls accurately without hallucinating resource keys or breaking layout invariants.
3. **Semantic Agent Bridge (`snapshot` / `act`):** Fast, structured state inspection and action execution for automated UI verification—upgrading [`.uitest/Driver.cs`](.uitest/Driver.cs) beyond slow UI Automation (`System.Windows.Automation`) tree walks and screenshots.

---

## 2. Non-Negotiable Pencil2 UI/UX Invariants

Every screen, control, behavior, and agent edit in `Pencil2.UI` and `Pencil2.App` must uphold these rules (established in [`.impeccable.md`](.impeccable.md) and [`GLOSSARY.md`](GLOSSARY.md)):

1. **Calm, Low-Noise Administrative Clarity:** Every border, badge, and semantic color must earn its place. Interfaces serve school administrators and support staff during long daily sessions.
2. **Explicit School-Year Disambiguation ([`GLOSSARY.md`](GLOSSARY.md)):**
   - Never use ambiguous labels like "السنة الحالية" or "السنة النشطة" for operational scoping.
   - Distinguish **Session school year (`سنة الجلسة`)**, **Current school year (`السنة الدراسية الحالية`)**, **Data school year (`سنة البيانات`)**, and **Document school year (`سنة الوثيقة`)**.
   - Every academic `ui:PageScaffold` screen must display the correct school-year concept in `Badge`. A bare value is insufficient when the user could confuse `سنة الجلسة`, `سنة البيانات`, or `سنة الوثيقة`.
3. **Identity & Context Before Forms:** Pin student/teacher identity, status, and `سنة البيانات` above scrollable form bodies and exceptional workflows (such as historical corrections).
4. **Missing Data vs. Recorded Negative Answers:** Never conflate `null` / uncollected fields ("لم تسجل المعلومة بعد") with an explicit negative answer ("لا") or empty filter results.
5. **Arabic RTL First + Bidi Numeric Isolation:**
   - Primary reading and keyboard flow is `RightToLeft` (`IBM Plex Sans Arabic` body, `Noto Kufi Arabic` display).
   - Codes (Massar, CIN, PPR), displayed dates (`dd/MM/yyyy` per `dotnet/docs/ui/ux-rules.md`), phone numbers, and numeric metrics use `FlowDirection="LeftToRight"` with the established cell alignment (`Ui.Cell.Number`) and tabular numerals (`Typography.NumeralAlignment="Tabular"`).
   - `yyyy-MM-dd` is reserved for persistence, import/export interchange, or test data where explicitly canonical; it is not the default user-facing date format.
   - Directional icons ([`Icons.cs`](dotnet/src/Pencil2.UI/Icons.cs)) and horizontal arrow-key behaviors (`Right` = previous/start, `Left` = next/end) must honor `FlowDirection.RightToLeft`.
6. **100% Dynamic Token Parity & Print Isolation:**
   - Zero hardcoded hex colors in XAML views; all `Pencil.*` brushes use `{DynamicResource ...}` and maintain 1:1 key parity across [`Colors.Light.xaml`](dotnet/src/Pencil2.UI/Themes/Colors.Light.xaml) and [`Colors.Dark.xaml`](dotnet/src/Pencil2.UI/Themes/Colors.Dark.xaml).
   - Do not hardcode a token count in docs or tests. Derive allowlists and parity checks from the resource dictionaries.
   - Print and PDF outputs ([`PdfDocumentTheme.cs`](dotnet/src/Pencil2.App/Common/Documents/PdfDocumentTheme.cs), `Pencil.Print.*`) remain strictly decoupled on white paper with black ink regardless of active app theme.

---

## 3. Plan Assessment & Current-Source Re-Audit

**Verdict:** the direction is sound. Keeping behaviors headless and native to WPF is the right architectural choice for an offline administrative application, and the plan correctly protects Arabic RTL, school-year semantics, print isolation, and automated guardrails. The highest-value correction is to stop treating a 2026-11-16 review as a fresh baseline: substantial Phase 0 work is already present in the current working tree.

### What is strong

- The native WPF stance avoids adding a second rendering stack to an application that already has a mature `Pencil2.UI`.
- The plan targets measurable friction: lookup ambiguity, repeated pointer work, focus loss, and inaccessible live feedback.
- It connects static XAML governance with interaction testing instead of relying on screenshots alone.
- It respects the existing calm institutional tone rather than proposing a visual redesign unrelated to the users' tasks.

### What still needs to be strengthened

1. **User outcomes before reusable controls:** every behavior needs a named school-administration workflow, a state/error contract, and an acceptance gate—not only a class API.
2. **Evidence before abstraction:** prove that the existing `ComboBox` + `SearchBox` cannot serve the target list before adding a complex `LookupPicker`; benchmark the 1,500-item case on representative hardware.
3. **Current-source truth:** resource-key drift, the grade correction card, the embedded teacher scaffold, most school-year badges, tabular numerals, and the status footer have changed since the cited review.
4. **Agent bridge safety:** a write-capable `act` is materially different from a read-only `snapshot`; it needs a separate opt-in, capability enforcement, redaction, and threat checks.
5. **Verification depth:** static tests already cover much of Phase 1. Missing coverage is runtime keyboard/focus behavior, visible error recovery, minimum-width/high-DPI usability, and assistive-technology validation.

### 2026-11-18 baseline status

| Prior claim | Current evidence | Planning implication |
| :--- | :--- | :--- |
| Broken `Pencil.SurfaceBg` / `Pencil.BorderDefault` references in six views | No remaining references in the scanned WPF source | Treat as resolved; add a permanent missing-`Pencil.*` reference test |
| Grade correction container lacks a card | `GradesSheetsView` now uses `Ui.Card` | Retain as a regression gate; no repeat implementation |
| Embedded teacher detail creates a nested header | `TeacherDetailView` strips chrome with `IsEmbedded="True"` | Add a view smoke/focus test rather than redesigning the composition |
| Eleven academic views lack a school-year badge | Most now bind `SchoolYear` | Audit semantics, notably `ExamsRoomsView` (missing badge) and `GradesResultsView` (export status occupying `Badge`) |
| Numeric cells and metrics lack tabular numerals | `Ui.Cell.Number`, `Ui.Text.Display`, and `Ui.Text.Metric` now set `Typography.NumeralAlignment="Tabular"` | Mark complete; protect in tests |
| Static “متصل / 100%” footer is misleading | Replaced with local-database status copy | Verify that status is truthful and either bind real state or remove health-like decoration |
| XAML governance does not exist | `XamlDesignRulesTests`, `TokenParityTests`, `ContrastTests`, and view smoke tests already exist | Extend existing suites; do not create parallel test infrastructure |

### 2026-11-18 Implementation Record

| Phase | Result |
| :--- | :--- |
| **Phase 0** | Implemented: remaining school-year semantic drift corrected, `Pencil.*` integrity coverage added, and `LookupPicker`/paging scope guards wired into Grade Sheet workflows. |
| **Phase 1** | Implemented: `skills/pencil2-ui/SKILL.md`, live timetable theme resource triplets, dynamic resource-key brush binding, teacher `DatePicker` projections, and both-theme contrast/print guards. |
| **Phase 2** | Implemented: `ArabicTextMatcher` and reusable native `LookupPicker`, adopted in Grade Sheet filters and timetable teacher selection; exact identifiers remain distinct from fuzzy labels. The interaction test covers a 1,500-item matcher pass under the declared one-second budget. |
| **Phase 3** | Implemented: RTL `RovingGridBehavior`, contiguous `SlotRangeBehavior`, `FocusRecovery`, and deduplicated `LiveAnnouncer`; adopted in daily absence correction, attendance slots, and the timetable grid. |
| **Phase 4** | Read-only snapshot milestone implemented: Debug-only/current-user named pipe, `PENCIL2_AGENT_BRIDGE=1`, bounded redaction-aware snapshots, `.uitest snapshot`, stale reference generation, and Release-symbol exclusion. `act` remains deliberately unshipped until a measured pilot and command-level authorization/audit design satisfy the stop gate. |

Automated implementation coverage is complete for the WPF/application contracts, including a Release output scan with no bridge endpoint or symbols. Final human usability sign-off, assistive-technology observation, and a real UIA-versus-`snapshot` workflow benchmark remain explicit acceptance work; this implementation record is not a claim of user-research completion.

---

## 4. Concept Mapping: `vercel-labs/ui` → Native `Pencil2.UI`

| `vercel-labs/ui` Layer | Purpose in UI SDK | Current `Pencil2` Equivalent | Gap / Planned Native Upgrade |
| :--- | :--- | :--- | :--- |
| `definePrimitive` + `createParts` | Unstyled state/slot contracts rendered uniformly across frameworks | Custom `Control` subclasses + `ControlTemplate`s in [`Templates.Layout.xaml`](dotnet/src/Pencil2.UI/Themes/Templates.Layout.xaml) | Keep WPF `Control` + `TemplatePart` pattern; standardize slot naming (`PART_*`) and state triggers. |
| `createPopup` + `createTypeahead` + `fuzzyScore` + `matchRanges` | Searchable comboboxes/pickers with ranked matching and Escape/focus handling | Plain `ComboBox`, [`SearchBox`](dotnet/src/Pencil2.UI/Controls/SearchBox.cs), or raw `TextBox` filters | **Prototype a native `LookupPicker`; build it and `ArabicTextMatcher` only if existing controls do not satisfy the large-list workflow.** |
| `createGridFocus` + `byCell` + `spatialMove` | Single tab-stop 2D arrow-key navigation across grids and button matrices | Default WPF `TabNavigation` (requires tabbing through every cell/toggle) | **Build `RovingGridBehavior`** (RTL-aware 2D arrow navigation with single Tab stop). |
| `createSelection` + `createCellRange` | Single/multi/Shift-range selection across lists and cell blocks | Minimal boolean attached property [`Selection.cs`](dotnet/src/Pencil2.UI/Controls/Selection.cs) | **Extend `Selection` / add `SlotRangeBehavior`** for Shift+Click & keyboard sweep on attendance/timetable slots. |
| `createFocusRecovery` | Restores focus deterministically when a clicked/active element disappears | Ad-hoc focus restoration in [`DialogWindow.xaml.cs`](dotnet/src/Pencil2.UI/Controls/DialogWindow.xaml.cs) & [`SearchBox.cs`](dotnet/src/Pencil2.UI/Controls/SearchBox.cs) | **Build `FocusRecovery` attached behavior** for inline clear buttons, drawers, and conditional editors (`CorrectionEditor`). |
| `announce` + `isRTL` | Screen reader live announcements & direction-aware keyboard math | Per-control `UIElementAutomationPeer` in [`FormField.cs`](dotnet/src/Pencil2.UI/Controls/FormField.cs) | **Extract `LiveAnnouncer` utility** + `RtlDirectionHelper` in `Pencil2.UI`. |
| `skills/ui-sdk/SKILL.md` + `llms.txt` | Compact, version-matched docs so agents compose primitives without hallucination | [`Pencil2.UI/README.md`](dotnet/src/Pencil2.UI/README.md) (prose architecture summary) | **Create `skills/pencil2-ui/SKILL.md`** with generated canonical token/style/control contracts. Mirror it only where a runtime explicitly requires it. |
| `@ui-sdk/core/testing` | Automated WAI-ARIA, keyboard, focus, and RTL contract checks | `XamlDesignRulesTests`, `TokenParityTests`, `ContrastTests`, view smoke tests, and manual [`GalleryWindow`](dotnet/src/Pencil2.UI/Gallery/GalleryWindow.xaml) inspection | **Extend existing XAML, RTL keyboard, focus, and view-level contracts** in `Pencil2.App.Tests`. |
| `@ui-sdk/core/agent` (`snapshot`, `act`, `query`) | Semantic component inspection & direct action execution without screenshots | External UIA scraper [`.uitest/Driver.cs`](.uitest/Driver.cs) + screenshots | **Pilot an optional read-only debug bridge; add `act` only after a local benchmark and security gate.** |

---

## 5. Pillar 1 — Baseline UI/UX Stabilization (Verify Remaining Drift First)

Before adding new behaviors, distinguish resolved regressions from live residuals. Completed work becomes a regression contract; only source-verified gaps remain implementation work.

1. **Lock already-fixed regressions (P0 gate):**
   - Extend the existing XAML rules test to assert that every `Pencil.*` resource reference resolves in the merged UI dictionaries, with color brushes resolving in both Light and Dark variants. Existing `Ui.*` validation alone does not catch a new misspelled `Pencil.*` key.
   - Add smoke coverage for the grade `CorrectionEditor` card and the embedded teacher-detail headerless mode.
   - Preserve the corrected `PageScaffold.Badge`, numeric-tabular, and RTL-direction contracts.
2. **Close the verified semantic drift (P1):**
   - Add an explicit school-year label/badge to [`ExamsRoomsView.xaml`](dotnet/src/Pencil2.App/Exams/Views/ExamsRoomsView.xaml).
   - Move `ExportStatusLabel` out of the `Badge` in [`GradesResultsView.xaml`](dotnet/src/Pencil2.App/Grades/Views/GradesResultsView.xaml); reserve the badge for the document/data-year concept and expose export state near the export action.
   - Keep counts, readiness, and totals in local summaries rather than using the school-year context badge for unrelated status.
3. **Finish the actual Grade Sheet filter friction (P1):**
   - Keep explicit `FormField` labels, but replace free-form categorical filters and manual page-number entry in [`GradesSheetsView.xaml`](dotnet/src/Pencil2.App/Grades/Views/GradesSheetsView.xaml) with constrained lookups and `ui:PagerControl`.
   - Validate that the primary command cannot load/save under an incomplete or invalid filter scope.
   - Re-audit `AbsencesView` against the current component set instead of assuming the raw filters described in the older review still exist.
4. **Teacher forms and dates (P2):**
   - The personal form is already largely aligned through proportional `Grid` layouts; do not refactor completed structure for uniformity's sake.
   - Replace date `TextBox` inputs in [`TeacherWorkspaceView.xaml`](dotnet/src/Pencil2.App/Teachers/Views/TeacherWorkspaceView.xaml) with the styled `DatePicker` or a deliberate masked/validated pattern, while displaying dates as `dd/MM/yyyy`.
   - Preserve the shared `ProfileForms` rules and non-color selection indicators.
5. **Dark-mode timetable palette (P2):**
   - Move timetable presentation colors from [`TimetableGridModel.cs`](dotnet/src/Pencil2.App/Timetable/TimetableGridModel.cs) to dynamic theme resources or a resource-key model. Verify text/background contrast in both themes.
   - Keep print palettes independent from application-theme palettes.
6. **Truthful local status (P3):**
   - The previous decorative “متصل / 100%” footer is gone. Do not reintroduce a health badge unless it is bound to real local state; the preferred replacement is last-backup time/health or no footer.

---

## 6. Pillar 2 — Composable Native WPF Behaviors (`Pencil2.UI`)

### 6.1 `LookupPicker` Control + `ArabicTextMatcher` (`Popup + Typeahead + FuzzyScore`)

**Problem Solved:** Administrators still type categorical values into raw `TextBox` filters in [`GradesSheetsView.xaml`](dotnet/src/Pencil2.App/Grades/Views/GradesSheetsView.xaml), while standard `ComboBox` dropdowns may become unwieldy for 50+ subjects, sections, teachers, or 1,500+ students in other assignment and movement workflows.

**Design (`Pencil2.UI/Controls/LookupPicker.cs` & `Pencil2.UI/Text/ArabicTextMatcher.cs`):**
- **Normalization & Ranking (`ArabicTextMatcher`):**
  - Strips Arabic tashkeel/harakat (`\u064B`–`\u065F`, tatweel `\u0640`).
  - Normalizes alef/hamza variants (`أ`, `إ`, `آ`, `ٱ` → `ا`), `ة` → `ه`, `ى` → `ي`, and Latin case/diacritics (`é`, `è`, `ê` → `e`).
  - Ranks candidates across primary label (`label_ar`), secondary label (`label_fr`), and identifier (`code` / Massar / PPR): exact code/prefix > word-start > contiguous substring > subsequence, exposing matched character spans (`MatchRanges`) for bold text highlighting.
- **Interaction Contract (`LookupPicker`):**
  - Closed state displays selected label + optional code badge + inline clear button, using the existing compact 28-unit control height rather than inventing a new control token.
  - Opening (`Click`, `Alt+Down`, `Enter`, or typing) anchors `PART_Popup` under the trigger and focuses `PART_SearchInput`.
  - `Up`/`Down` moves highlight across virtualized items without losing search input caret; `Enter` commits the highlighted item, closes the popup, and restores focus to `PART_Trigger`; `Escape` dismisses without mutating `SelectedValue`.
  - Announces match count changes (`"{0} نتائج"` / `"لا توجد نتائج"`) via `LiveAnnouncer`.
- **Adoption gate:** first prototype the target view with the existing `ComboBox`/`SearchBox` and a virtualized sample. Build `LookupPicker` only if the prototype proves a real gap for 50+ or 1,500-item lists in both mouse and keyboard workflows.
- **Data-safety gate:** normalization may broaden ranking, but displayed labels and exact identifiers remain unchanged. An ambiguous fuzzy match must never silently select a different student, teacher, class, or subject.
- **Performance gate:** query matching must not block typing or clear selection unexpectedly; cancel stale searches, keep virtualization active, and record a representative 1,500-item baseline before fixing a performance budget.
- **Primary Adoption Targets:** Filter bars in `GradesSheetsView` (Cycle, Section, Subject, Semester + replacing manual page `TextBox` with `ui:PagerControl`), teacher/subject assignment pickers, and student movement forms. Adopt in `AbsencesView` only if constrained class/student filters are introduced and validated; the current source review does not establish those as active fields.

### 6.2 `RovingGridBehavior` & `SlotRangeBehavior` (`createGridFocus + spatialMove + createCellRange`)

**Problem Solved:** Marking the daily period slots per student in [`DailyAbsencesView.xaml`](dotnet/src/Pencil2.App/Absences/Views/DailyAbsencesView.xaml) or navigating cells in [`WeeklyTimetableGrid.xaml`](dotnet/src/Pencil2.App/Timetable/Views/WeeklyTimetableGrid.xaml) currently forces repetitive pointer clicking or linear `Tab` presses through dozens of buttons.

**Design (`Pencil2.UI/Behaviors/RovingGridBehavior.cs` & `SlotRangeBehavior.cs`):**
- **Single Tab Stop (`RovingGridBehavior`):**
  - Container enters once via `Tab` (focusing the active or first cell) and exits on the next `Tab` (`KeyboardNavigation.TabNavigation="Once"`).
  - **RTL-Aware Spatial/Grid Arrows:** When `FlowDirection == RightToLeft`, `Key.Left` advances to the next logical column (period `H1 → H2`) and `Key.Right` moves back (`H2 → H1`); `Key.Down` / `Key.Up` move to the same period in the next/previous row; `Home` / `End` jump to first/last slot in the row.
- **Fast Multi-Slot Toggling (`SlotRangeBehavior`):**
  - `Space` toggles the focused slot.
  - `Shift + Left/Right` or `Shift + Click` applies the anchor slot's state across a contiguous period range (e.g., marking morning sessions `M1–M4` absent in two keystrokes instead of four mouse clicks).
- **Adoption gate:** prove the behavior on one attendance grid and one timetable grid. Keep WPF's native `DataGrid` navigation when it already provides the same accessibility and do not attach a second competing keyboard model.
- Range selection must announce both endpoints and the number of affected slots before commit; destructive/bulk operations need an undo or confirmation path that matches the existing domain rules.

### 6.3 `FocusRecovery` & `LiveAnnouncer` (`createFocusRecovery + announce`)

**Design (`Pencil2.UI/Behaviors/FocusRecovery.cs` & `Pencil2.UI/Accessibility/LiveAnnouncer.cs`):**
- **`FocusRecovery.FallbackTarget`:** Attached property for buttons/containers whose action hides or unloads themselves (inline clear buttons, chip removal, closing `CorrectionEditor` or `DetailDrawer`). When keyboard focus is inside the collapsing subtree, focus automatically transfers to the declared fallback element on the UI `Dispatcher` instead of resetting to the window root.
- **`LiveAnnouncer.Announce(FrameworkElement scope, string message, bool assertive = false)`:** Reusable helper generalizing the `UIElementAutomationPeer` + `AutomationEvents.LiveRegionChanged` pattern already proven in [`FormField.cs`](dotnet/src/Pencil2.UI/Controls/FormField.cs) for filter counts, save confirmations, and batch actions.
- Announcements must be deduplicated and scoped to the active page. Do not announce every keystroke, expose sensitive values, or use assertive live regions for routine success.

---

## 7. Pillar 3 — Agent-First Authoring Guardrails & Automated UI Checks

In `vercel-labs/ui`, agents write high-accuracy UI code because the package ships a tight skill (`skills/ui-sdk/SKILL.md`) plus automated WAI-ARIA/RTL tests (`@ui-sdk/core/testing`). We mirror both for `Pencil2.UI`:

### 7.1 Authoritative Agent Skill (`skills/pencil2-ui/SKILL.md`)
Create a concise, zero-prose-fluff skill file read by agents whenever `.xaml` or `Pencil2.UI` files are touched:
- **Exact Canonical Resource Keys:** Generate an allowlist from the active theme/style dictionaries rather than maintaining a copied count. Explicitly ban common hallucinations (`Pencil.SurfaceBg`, `Pencil.BorderDefault`, `StaticResource` on theme brushes, raw `#RRGGBB` in views).
- **Layout Recipes:** Copy-ready patterns for `ui:PageScaffold` (mandatory school-year context in `Badge`, never nested), 2-column `ProfileForms` grids (banning ragged multi-width `WrapPanel` forms), `ui:FormField`, `ui:StateView`, `ui:LookupPicker`, and `Ui.Cell.Number` bidi isolation. Bind `Badge` to a glossary-aware label (for example, `سنة الجلسة 2026/2027`); bind only the raw value where the surrounding label already names the concept.
- **Glossary Checklist:** Quick verification table for `سنة الجلسة`, `سنة البيانات`, `سنة الوثيقة`, and `السنة الدراسية الحالية`.
- **Evidence and ownership:** The skill points to `dotnet/docs/ui/ux-rules.md` and `design-system.md` as sources of truth. It must not duplicate mutable values, token counts, or business rules in prose.

### 7.2 XAML & Interaction Contract Tests (`Pencil2.App.Tests`)
Extend the existing [`Pencil2.App.Tests`](dotnet/tests/Pencil2.App.Tests/Pencil2.App.Tests.csproj) suites (`XamlDesignRulesTests`, `TokenParityTests`, `ContrastTests`, view smoke tests):
1. **`XamlResourceIntegrityTests`:** Scans every `.xaml` file in `Pencil2.UI` and `Pencil2.App`, asserting:
   - Every `{DynamicResource Pencil.*}` and `{StaticResource Pencil.*}` / `{StaticResource Ui.*}` key exists in merged dictionaries. Implement this in or alongside `XamlDesignRulesTests`; do not fork a competing scanner.
   - Zero `Pencil.*` color brushes are referenced via `StaticResource`.
   - Zero raw `#RGB` / `#RRGGBB` / `#AARRGGBB` literals exist outside `Colors.Light.xaml` and `Colors.Dark.xaml`.
   - Zero nested `<ui:PageScaffold>` elements exist inside Views that can be hosted as child tabs.
2. **STA Behavior Unit Tests:** Headless STA tests verifying `ArabicTextMatcher` normalization/ranking, `RovingGridBehavior` RTL arrow key mapping, and `FocusRecovery` fallback transfer.
3. **View/Interaction Tests:** Smoke the critical views in both themes, keyboard-only traversal, popup focus return, `IsEmbedded` header suppression, visible validation, and read-only/historical states.
4. **Print Regression Tests:** Ensure application theme changes cannot affect page color, ink, font embedding, `سنة الوثيقة`, or the two-page teacher-form budget.

---

## 8. Pillar 4 — Semantic Agent UI Bridge (`.uitest` Upgrade)

### Why Upgrade `.uitest/Driver.cs`
The UI SDK benchmark is useful as a hypothesis, not as evidence for native WPF: agents operating with a semantic bridge may reduce UIA traversal and screenshot cost, but Pencil2 must measure its own scripted workflows. Currently, [`.uitest/Driver.cs`](.uitest/Driver.cs) relies solely on external Windows UI Automation (`System.Windows.Automation`) queries and bitmap screenshots (`shot`).

Adopt the bridge only if a local benchmark shows a material benefit over the existing UIA path after runtime-stability, audit, and security costs are included.

### Target Design (`#if DEBUG` Opt-In Bridge)
Guard behind `#if DEBUG` and explicit environment variable `PENCIL2_AGENT_BRIDGE=1` so production builds have **zero attack surface and zero overhead**:

1. **Named-Pipe Endpoint (`Pencil2.App/Diagnostics/AgentUiBridge.cs`):**
   - Listens on local user-only pipe `\\.\pipe\pencil2-ui-agent-<pid>`.
   - **`snapshot`:** Executes on `Application.Current.Dispatcher` and returns compact UTF-8 JSON (< 4 KB typical):
     ```json
     {
       "route": "GradesSheets",
       "title": "لوائح النقط",
       "sessionSchoolYear": "2026/2027",
       "dataSchoolYear": "2026/2027",
       "state": "Content",
       "controls": [
         { "ref": "f1", "kind": "LookupPicker", "label": "القسم", "value": "3/1", "error": null, "actions": ["setValue", "clear"] },
         { "ref": "cmd_save", "kind": "Button", "label": "حفظ", "enabled": true, "actions": ["invoke"] }
       ]
     }
     ```
   - **`act`:** Accepts `{ "steps": [{ "ref": "f1", "action": "setValue", "args": ["3/2"] }] }`, validates that target controls/commands are enabled and editable (respecting `ClosedYearBackstop` / UI read-only states), applies mutations through the real binding/`ICommand` pipeline, awaits idle `Dispatcher`, and returns the delta snapshot + any validation/InfoBar messages.
2. **CLI Integration in [`.uitest/Driver.cs`](.uitest/Driver.cs):**
   - Add `snapshot` and `act <json>` subcommands to `Driver.cs`, keeping existing UIA `shot` / `tree` commands strictly for final visual layout/print rendering checks.
3. **Security and data-safety contract:**
   - Ship `snapshot` as the first, read-only milestone. `act` requires a separate explicit opt-in (for example, `PENCIL2_AGENT_BRIDGE_ALLOW_WRITE=1`), a per-process capability, and an allowlist of exposed actions.
   - Execute mutations through the same application commands/services as a user action. The bridge must not bypass `ClosedYearBackstop`, confirmation, validation, authorization, audit, or save semantics.
   - Redact passwords, recovery values, CIN/PPR/Massar details, and student contact or health data from snapshots unless a test scenario explicitly requests a narrow allowlisted field.
   - Authenticate and constrain the local pipe, cap request size, time out UI dispatch, reject stale references, and never log raw `snapshot`/`act` payloads.
   - Verify release builds contain no bridge endpoint or symbols. Debug-only compilation is necessary but not sufficient; runtime enablement and write permission are separate gates.

---

## 9. Experience Outcomes, Acceptance Matrix & Rollout

### 9.1 User-Critical Journeys

| Journey | Acceptance outcome |
| :--- | :--- |
| Enter a grade sheet | User can identify the data school year, constrain class/subject/semester, navigate the rows, save once, and see exactly which rows failed without losing valid edits |
| Mark daily absence | User can enter the grid once by keyboard, select individual/ranges of periods in RTL order, preview/commit the batch, and recover focus after a row or editor disappears |
| Find a student, teacher, class, or subject | Typing Arabic, accented French, or an exact code exposes a ranked and visible result; Enter selects only the highlighted record; Escape preserves the previous selection |
| Open/edit a teacher profile | Identity and data year stay visible; directory state survives in-page navigation; historical/read-only state is unmistakable; the personal form and printed document use the same data snapshot |
| Perform a historical correction | The user sees reason, scope, data year, old value, and new value; review/confirm is separate from ordinary save; cancellation preserves the current record |
| Preview/print a document | Document year, identity, branding, page count, and white/black print rendering remain correct in either app theme and at every supported DPI |

### 9.2 State Contract

Every migrated feature must define and visibly distinguish:

- initial, loading, loaded, empty-data, no-filter-results, no-search-results, validation error, operation failure, partial failure/success, unsaved changes, success, and read-only/closed-year states;
- a recovery action for each blocking state (`Retry`, `Clear filters`, `Cancel`, `Return to directory`, or a scoped edit/correction action);
- save/operation scope and the first invalid field, with focus and polite/assertive announcements chosen intentionally;
- empty search and loading transitions that do not erase a previous valid selection or selected identity.

### 9.3 Definition of Done for Every Phase

1. **Static correctness:** `dotnet test` passes with zero unresolved `Pencil.*`/`Ui.*` references, theme parity, and XAML-design-rule regressions.
2. **Behavior correctness:** STA and `.uitest` scenarios cover keyboard, RTL arrow order, focus recovery, cancellation, dirty state, error recovery, and read-only/historical paths.
3. **Visual/accessibility correctness:** both themes work at 100% and common Windows scaling/DPI, minimum supported window width, long Arabic/French labels, and 200% text scaling where WPF supports it; focus is visible and no state depends on color alone.
4. **Data correctness:** no workflow can ambiguously change records from a different school year or silently replace a fuzzy-match target; exact identifiers win over approximate labels.
5. **Performance correctness:** no blocked typing, hidden unvirtualized population, or layout rebuilding per keystroke on representative large lists; compare to the recorded baseline before and after.
6. **Print correctness:** screen palette never leaks into official output; the document uses `سنة الوثيقة`, stable identity, and the expected page budget.
7. **User validation:** an administrator completes the critical journeys without coaching and can identify the current school-year scope, recovery action, and final save/print result.

### 9.4 Rollout and Stop Criteria

- Migrate one real workflow before promoting a control to the shared design system. Do not normalize every view to a new primitive in the same change.
- Prefer additive, reversible steps and a short feature boundary; avoid maintaining two duplicate control systems indefinitely.
- Keep a screenshot/keyboard/print baseline for the first migrated grade, absence, and teacher workflow.
- Stop a proposed `LookupPicker`, behavior, or agent bridge if its measured user or test improvement does not justify the added code and maintenance.
- Do not treat agent automation, decorative polish, or a redesigned shell as substitutes for fixing the wrong school-year scope, lost focus, or ambiguous save/error states.

---

## 10. Phased Implementation Roadmap

| Phase | Scope | Key Deliverables / Target Files | Effort | Verification Gate |
| :---: | :--- | :--- | :---: | :--- |
| **Phase 0** | Source Re-Audit & Regression Gates | Validate the 2026-11-18 resolved baseline, fix the remaining `ExamsRoomsView`/`GradesResultsView` year-badge semantics, replace the Grade Sheet manual filter/page pattern, and extend `XamlDesignRulesTests` to resolve all `Pencil.*` keys. | **0.5–1 day** | `dotnet test` passes with **0** unresolved `Pencil.*`/`Ui.*` keys, and the remaining source gaps are represented by failing-then-passing tests. |
| **Phase 1** | Agent Skill & Design System Polish | Create `skills/pencil2-ui/SKILL.md` from canonical docs; add dynamic timetable palette resources; validate non-color selection; keep existing tabular/contrast work protected. | **1 day** | `TokenParityTests`, `ContrastTests`, `XamlDesignRulesTests`, and both-theme view smoke tests remain green. |
| **Phase 2** | `ArabicTextMatcher` + `LookupPicker` Control | Benchmark an existing-control prototype first; add `ArabicTextMatcher` + `LookupPicker` only if justified; migrate one Grade Sheet workflow and one secondary lookup, including `ui:PagerControl` and real states. | **2–3 days** | STA/unit tests plus a keyboard/user-journey scenario cover Arabic hamza/tashkeel, French/code ranking, no-result and error states, `Up`/`Down`/`Enter`/`Escape`, cancellation, and focus return. |
| **Phase 3** | 2D Grid & Focus Recovery Behaviors | Add `RovingGridBehavior`, `SlotRangeBehavior`, `FocusRecovery`, and `LiveAnnouncer` in `Pencil2.UI`; wire into the complete `DailyAbsencesView` slot matrix, `WeeklyTimetableGrid`, and conditional editors/drawers. | **1.5–2 days** | STA keyboard tests verifying RTL `Left`/`Right`/`Up`/`Down`, single Tab stop, `Shift` range toggle, and fallback focus on hide. |
| **Phase 4** | Optional Debug Semantic Agent Bridge (`.uitest`) | Pilot read-only `#if DEBUG` `snapshot`; benchmark against UIA before adding separately opted-in `act`; enforce capability, redaction, payload, and release-exclusion gates. | **1–2 days** | Local benchmark demonstrates value; a scripted read-only snapshot workflow succeeds; any write path uses real commands and cannot bypass validation or year guards; Release build is verified bridge-free. |
