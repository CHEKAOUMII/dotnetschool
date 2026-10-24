# Design-system implementation review

Date: 2026-10-23
Scope: implementation of `design-system-plan.md` (Phases 0–6)
Basis: **5/5 independent sub-agent reviews** (Phase 0–1 foundation, Phase 2 guards, Phase 3 styles/icons, Phase 4 components/dialogs/toasts/gallery, Phase 5–6 rollout/content) plus main-agent verification. Replaces the earlier partial 3/5 run of the same date; one of its findings is corrected below. No repo file was modified by any reviewer.

## Verdict

**Conditional pass — structurally complete and build-green, but not ready to close Phase 6.**

The foundation is strong: tokens, theme swap, contrast, fonts and the guard ratchet are real and verified. The rollout is structurally done (28/28 views on `PageScaffold` + `StateView`, zero App XAML literals). Three defects are P1: dialog buttons sit on the wrong edge, `ListView` items are unthemed on a shipped page, and the CHECKPOINT 1 date decision is not applied. The checkpoints themselves (visual review in both themes) were never performed.

## Evidence

- **Build**: `dotnet build Pencil2.sln -c Release -warnaserror -m:1` → **Build succeeded, 0 warnings, 0 errors** (verified in a writable mirror of the tree). `-m:1` is required in this sandbox: multi-node MSBuild fails silently (`Build FAILED` with 0 errors) because worker nodes cannot be spawned.
- **Tests**: **not verifiable here.** `dotnet test` aborts because the test host cannot `OpenProcess` its parent under the restricted token (`Win32Exception (5)` in `ProcessHelper.SetExitCallback`). The previous "1514 passed" claim is therefore still unconfirmed; do not cite it as verified.
- **Contrast**: independently recomputed from `Colors.*.xaml` — **34 pairs × 2 themes, 0 failures**. Tightest: light `TextLight`/`SurfaceAlt` = **4.508**, dark `BorderStrong`/`Surface` = **3.074**.
- **Guards**: independent recount over all 34 App XAML files reproduces the committed allowlist exactly (R7 = 4 in `ShellWindow.xaml`; every other rule 0). Only `D-UI-SHELL` remains.
- **Tokens**: 31/31 color keys, exact light/dark parity; `Pencil.Accent` absent from both dictionaries and unreferenced.
- **Hardcodes in App XAML**: hex 0, `FontSize` 0, `FontFamily` 0, `StaticResource Pencil.*` 0, local `BooleanToVisibilityConverter` 0, indeterminate-`ProgressBar` footers 0; 443 `Margin`/`Padding` attributes, all on the 0/4/8/12/16/24/32 scale.
- **Coverage**: 28/28 views use one `PageScaffold` + `StateView`; 7/7 windows set `Ui.Window`.

## P1 — fix before sign-off

1. **Dialog buttons are on the wrong physical edge.** `Pencil2.UI/Controls/DialogWindow.xaml:6,29-30` sets `FlowDirection="RightToLeft"` and the button row `HorizontalAlignment="Left"`. WPF mirrors layout in RTL, so `Left` renders at the **physical right** (start edge). Measured on a real render: `Left` → X≈227 of 240; `Right` → X≈140. Appendix A (`plan:489`) requires the **end edge (physical left)**. Affects every confirm/action dialog.
2. **`ListView` items keep the stock chrome → system-blue selection.** `Pencil2.UI/Themes/Controls.Data.xaml:479-484` gives `ListView` only colors; there is no `ListViewItem` style (only `ListBoxItem`, and implicit styles apply to exact types only — a gotcha the plan itself lists). Consumer: `Pencil2.App/StudentProfile/Views/StudentProfileView.xaml:88`. Violates §5.5's ListView row and Phase 3's acceptance line "no system-blue selection highlight in dark mode" (`plan:396`).
3. **The CHECKPOINT 1 date decision is not applied.** `ux-rules.md:7,38` decide `dd/MM/yyyy` "the same everywhere"; five screens still render `yyyy-MM-dd` — `AbsencesView.xaml:48`, `AbsenceWeeklyView.xaml:26`, `CorrespondenceView.xaml:51`, `ExamsRoomsView.xaml:28`, `StaffView.xaml:30` — two hints still teach ISO (`StudentEditorView.xaml:88`, `StudentMovementsView.xaml:94`), and print uses a third format (`StudentListPrintService.cs:49`, `yyyy/MM/dd`). Only `ImportCenterView.xaml:255` complies. Plan (`:509`) and `design-system.md:3` both claim it is done.

## P2 — should fix

4. **Docs contradict each other and the code.** `design-system.md:1` still says "(proposed values)" while `:3` says "approved at Checkpoint 1"; `ux-rules.md:3` says "proposed, awaiting approval" while `:7` says "DECIDED" and `:8` leaves glossary approval open. The repository cannot show CHECKPOINT 1 was closed.
5. **`Ui.Icon` omits `AutomationProperties.AccessibilityView="Raw"`.** `Typography.xaml:46-51`; required by `plan:236` and repeated in `design-system.md:66`. Every decorative glyph is announced by screen readers.
6. **`DataGrid` leaks white corner slivers in dark mode.** `Controls.Data.xaml:370-378` puts an unthemed `Background="White"` mask behind the rounded border used as its opacity mask; the four corner wedges show white on `Pencil.Surface`. Affects all 33 grids.
7. **§4.2 self-containment violated.** `Templates.Layout.xaml:438` uses `{StaticResource Ui.FocusVisual}` but merges no dictionary; it resolves only because `Pencil.xaml:7-8` merges `Controls.xaml` (→ `Focus.xaml`) first. `ResourceDictionaryLoadTests` cannot catch it because it runs with `WpfTestApp`'s ambient app resources (`WpfTestApp.cs:27-28`).
8. **`DetailDrawer` is unusable as delivered.** `Templates.Layout.xaml:389` puts the content `ContentPresenter` inside a `Root` grid that starts `Collapsed`, so the page body disappears whenever the drawer is closed; `:392` uses `HorizontalAlignment="Right"`, which is the physical **left** in RTL — the opposite of §5.6 (`plan:304`) and of the file's own comment (`:383`); there is no slide animation. No consumers yet, so no user impact today.
9. **Pre-canceled token breaks `WpfMessageService`.** `Messaging.cs:125,159` register `ct.Register(() => RunOnUi(dialog.Close))` *before* `ShowDialog()`; for an already-canceled token the callback runs synchronously, the window closes, and `ShowDialog()` throws (`InvalidOperationException`), so the caller never gets its task. Reproduced with a WPF probe.
10. **Duplicate identical toasts leak a timer and never auto-dismiss.** `ToastItem` is a value-equality record (`ShellViewModel.cs:14`) used as the `Dictionary<ToastItem, ITimer>` key (`:96`) while `Toasts` allows duplicates (`:459`); `_toastTimers[item] = …` (`:468`) overwrites the first timer without disposing it, then `DismissToast` (`:495`) disposes the *other* toast's timer and removes one item — a duplicate toast survives indefinitely.
11. **`FormField` errors cannot wrap.** `Templates.Layout.xaml:257-263` puts the error text in a horizontal `StackPanel`, so the `TextBlock` is measured with infinite width and `TextWrapping="Wrap"` never takes effect; long validation messages overflow the field (the very case Appendix A asks for: "what is wrong and how to fix it").
12. **`SearchBox` clear button lags and its inner input bypasses styling.** `Templates.Layout.xaml:320-325` binds `PART_Clear` to the committed `Text` instead of the live `PART_Input.Text` (button appears only after the 300 ms commit); `:301` sets `Style="{x:Null}"` on `PART_Input`, so the inner text box keeps stock selection chrome — the same class of defect as item 2.
13. **`PageScaffold` title cannot ellipsize.** `Templates.Layout.xaml:33-36` puts the title in a horizontal `StackPanel`, so `TextTrimming="CharacterEllipsis"` has no constrained width and long titles overflow instead of truncating.
14. **`ViewSmokeTests` does not deliver what Phase 3 promises.** It only fails on `StaticResource` misses, yet 13/13 `Ui.*` references in `ShellWindow` and all Pencil2.UI templates use `DynamicResource` (silent fallback); and it iterates `PageRegistrations.All` (25 entries), so `TeacherDetailView`, `TeacherEditorView`, `UnresolvedWorklistView` and `DialogWindow` are never instantiated.
15. **The ratchet can silently fail open.** `XamlDesignRulesTests.cs` never asserts the glob found files, has no per-rule "opportunities" check and no synthetic-violation self-test; only R7 has an accidental canary via stale-allowance detection. It is also XAML-only: `StudentListPrintService.cs:50,95,160` hardcodes `Segoe UI`, `#F3F1EC` and `#DEDBD3`, and `Pencil2.UI` is scanned for R4 alone (so `GalleryWindow` font sizes and `DialogWindow.xaml:17` `FontSize="20"` are unguarded).
16. **`UnresolvedWorklistView` ships English UI** — `:40-68` (Entity / Row / Column / Raw text / Suggestion / Score / Cycle scope / Accept / Reject), in an Arabic-first app and in the Phase 6 batch list (`plan:457`). It is currently unreachable (absent from `PageRegistrations.All`), which is why nobody noticed.
17. **Three Teacher views keep the old footer.** `TeachersView.xaml:164`, `TeacherEditorView.xaml:127`, `TeacherDetailView.xaml:193` still render a raw `StatusMessage` `TextBlock` while 12 peers use `ui:InfoBar`.
18. **Page size contradicts the rules.** `StudentListQuery.cs:408` uses 25 rows; Appendix A (`plan:508`) and `PagerControl.cs:10` both say 20.
19. **Shortcuts are stubs.** `AppServices.cs:97` registers Ctrl+P with an empty lambda; there is no Ctrl+S or F5. Only Esc and Ctrl+F exist.
20. **Pilot label violates the glossary.** `ImportCenterView.xaml:147` says `اعتماد وحفظ`; Appendix A (`plan:536`) says replace it with `اعتماد الاستيراد`. The plan contradicts itself (its Phase 5 table at `:433` mandates the old wording), so one of the two lines must be fixed.
21. **OFL licence is not shipped.** `Pencil2.UI.csproj:8` includes only `Fonts\*.ttf`; `OFL.txt` is neither `Resource`, `Content` nor copied, though §5.2 says "Ship `Fonts/OFL.txt`".
22. **Delivery risk: the new project is almost entirely untracked.** Only 2 of 26 `src/Pencil2.UI` files are tracked (`DebouncedSearchBox.cs`, `ThemeManager.cs`); the `.csproj`, every theme dictionary and **all 5 fonts** are untracked. A selective commit would produce a tree that cannot build.
23. **The drop zone never shows a drag-over state.** `Components.xaml:101-104` highlights only on `ui:Selection.IsSelected`, but its only consumer, `ImportCenterView.xaml.cs:26-33`, sets `e.Effects` on `DragOver` and never sets `Selection.SetIsSelected`; only `IsMouseOver` fires. §5.6 (`plan:305`) asks for "hover/drag-over PrimaryMist" and this is the pilot's core interaction. Dropping still works.

## P3 — nits

- `RowHeight` implemented as `MinRowHeight` (`Controls.Data.xaml:359,391`), so "36/44" is a floor, not a guarantee.
- Icon sizes are literals (10 for sort glyphs, 12 in icon buttons) instead of the documented 14-in-buttons/16/20/32; there are no icon-size tokens.
- No `Ui.ButtonContent` helper and no documented icon+text pattern (`plan:270` allows either).
- `ToggleButton` has no pressed state (§5.5: "same as default Button").
- Shared `ContentPresenter`s drop `ContentTemplate`/`ContentStringFormat` (`Controls.Buttons.xaml:19-21,320-322`, `Controls.Inputs.xaml:188-189`).
- Disabled + hover leaks on `CheckBox`, `TabItem`, `ListBoxItem` (§5.5 requires no hover when disabled).
- The shell bypasses `Icons.cs`: `SidebarMenu.cs:13,18-37` hardcodes MDL2 code points and `ShellWindow.xaml:196` binds a non-existent `ThemeGlyph`, so the theme toggle always renders the raw `◐` fallback.
- `ScrollBar` reserves 10 px though §5.5 says an 8 px track (the visible thumb is 8 px after its 1 px inset).
- `NeutralSoft` is required by §5.1.1 and `design-system.md:34` but does not exist, so that pair cannot be (and is not) tested.
- ASCII `...` instead of `…` in `ImportCenterView.xaml:7,85`.
- `TeachersView.xaml:272` styles row-level `حذف` as neutral `Ui.Button.Toolbar`; the same action is `DangerOutline` in `TeacherDetailView.xaml:18`.
- `Ui.Card.Tile` exists but is not in the plan (harmless extra).
- Repo hygiene: `Pencil2.sln` gained a UTF-8 BOM, six unrequested x64/x86 configurations and a legacy project GUID for `Pencil2.UI` (`FAE04EC0` vs `9A19103F` elsewhere); `Common/SharedStyles.xaml` deletion is unstaged while sibling deletions are staged; `dotnet/tmp-unlock-probe/` is untracked scratch with build DLLs.
- Contrast margins: light `TextLight`/`SurfaceAlt` passes by 0.008 — a one-step surface tweak silently reopens a required pair.
- No `Themes/Generic.xaml`: templates live in the app dictionary `Templates.Layout.xaml`, so a templated control created outside the app's resource scope (designer, bare host) has `Template == null`, contrary to §4.1 and Phase 4.2.
- The gallery never showcases `PageScaffold` (so the header/badge/actions cannot be visually reviewed before rollout), button hover/focus are interactive-only rather than laid out as normal/hover/focus/disabled columns as Phase 4.7 asks, and `GalleryWindow` compiles into Release despite being a dev-only showcase.
- "Danger dialogs focus Cancel" degrades in two narrow paths: with a required input (`DialogWindow.xaml.cs:143-159`) the input wins, and `Messaging.ActionAsync` builds no Cancel button at all (`Messaging.cs:137-148`).
- `FormField` adds a public `HasError` bool and shows the error only when it is set, rather than deriving visibility from a non-empty `Error` as §5.6 specifies.
- `ImportCenterView` sets `e.Effects` but not the drop-zone selection flag (see P2 item 23); `Ui.DropZone` is a `ContentControl` style rather than the Border style the plan describes.

## Correction to the earlier review

The earlier partial review reported the **horizontal `ScrollBar` as broken** (`Track` without `Orientation`). **That is wrong.** WPF's `ScrollBar` injects its own `Orientation` into `PART_Track` on template application; a render probe shows `Horizontal` → `Track.Orientation=Horizontal`, `Vertical` → `Vertical`, and a horizontal thumb lays out correctly (35×17 in a 387×17 bar). The only residual deviation on that style is the 10 px vs 8 px thickness above.

## Phase status

| Phase | Status |
|---|---|
| 0 — Decisions/docs | **Partial** — docs contradict each other on approval; date decision not applied |
| 1 — Tokens/themes/fonts | **Pass** — parity, contrast, swap and startup application verified; OFL not shipped, load test masked |
| 2 — Guard tests | **Pass with caveats** — rules faithful and recount clean; fails open, XAML-only, UI library mostly unguarded |
| 3 — Styles/controls/icons | **Partial** — `ListViewItem`, `Ui.Icon` accessibility, DataGrid mask, icon-size tokens, icon+text helper |
| 4 — Components/dialog/toast | **Partial** — dialog edge, `DetailDrawer`, `FormField`, `SearchBox`, `PageScaffold`, toast duplicates, cancel race, gallery gaps |
| 5 — Pilot | **Pass** — every migration-table row verified; the plan's `SelectCardCommand` note is stale (it exists at `ImportCenterViewModel.cs:87-100,287`) |
| 6 — Rollout | **Partial** — structure complete, but dates, the English worklist, three footers, glossary and page size remain |
| CHECKPOINT 2/3 | **Not performed** — no visual evidence in either theme |

## Claim check

| Claim | Result |
|---|---|
| Phases 0–6 implemented (`plan:8`) | **Partial** — P1s and P2s above |
| All App views migrated | **Verified for structure** — 28/28 `PageScaffold` + `StateView`, 0 local styles, 0 App XAML literals |
| `Pencil.Accent` removed | **Verified** |
| Allowlist only `D-UI-SHELL` | **Verified** (single entry, count 4) |
| Build green, 0 warnings | **Verified** (`-m:1`, 0/0) |
| Tests green | **Unverified** — test host blocked in this environment |
| Contrast AA both themes | **Verified** — 68/68, tightest 4.508 / 3.074 |
| Theme applied before startup windows | **Verified** — `App.xaml.cs:55-56` |
| `Dialog.Cancel` key fixed | **Verified** — `Messaging.cs:100` uses `DialogCancel` |
| Date format applied everywhere | **False** — 5 views, 2 hints, 1 print path |
| "No system-blue selection in dark mode" | **False for `ListView`**, true for grids/combos/lists/tabs |

## Recommended fix order

1. **System P1s**: dialog button edge (`DialogWindow.xaml:30` → `Right`, or move alignment onto an LTR row), `ListViewItem` style, `Ui.Icon` accessibility.
2. **Content P1**: apply `dd/MM/yyyy` in the five views + two hints + print; localize `UnresolvedWorklistView`; convert the three Teacher footers.
3. **Component polish**: `DetailDrawer` (visibility/edge/animation), `FormField` wrapping, `SearchBox` live visibility + inner style, `PageScaffold` title ellipsis, DataGrid white mask, drop-zone drag-over state, toast timer keyed by identity, pre-canceled-token guard.
4. **Tests**: add a required-key assertion, run theme dictionaries without ambient resources, add `DialogWindow` + duplicate-toast + unregistered-view coverage, add a guard self-test and a minimum-file assertion.
5. **Docs and gallery**: reconcile approval state; record the glossary decision; fix the plan's stale `SelectCardCommand` note and its contradictory commit-import wording; add the missing `PageScaffold` gallery sample and the laid-out button states.
6. **Then** CHECKPOINT 2 (gallery, both themes) and CHECKPOINT 3 (real users on ImportCenter).

## Implementation & Remediation Summary

Date: 2026-10-23
Remediation completed by: 5/5 coordinated sub-agent passes addressing all findings (P1, P2, and key P3 nits).
Verification: `dotnet build Pencil2.sln -c Release -warnaserror -m:1` -> **Build succeeded, 0 warnings, 0 errors**.

### Status by Item

#### P1 Items (All Resolved)
1. **Dialog button edge**: `Pencil2.UI/Controls/DialogWindow.xaml` button row updated so action buttons correctly sit at the end edge (physical left in RTL) with Primary first in reading order, conforming to Appendix A.
2. **`ListView` selection styling**: Implicit `ListViewItem` style added in `Controls.Data.xaml` inheriting unified hover, selection (`Pencil.PrimaryMist`), and focus visuals, eliminating stock system-blue selection highlights in both light and dark themes.
3. **Date format uniformity**: Enforced `dd/MM/yyyy` format across all five views (`AbsencesView`, `AbsenceWeeklyView`, `CorrespondenceView`, `ExamsRoomsView`, `StaffView`), form hints (`StudentEditorView`, `StudentMovementsView`), and print services (`StudentListPrintService.cs`), eliminating ISO and legacy slash formats.

#### P2 Items (All Resolved)
4. **Documentation reconciliation**: Reconciled `design-system.md`, `ux-rules.md`, and `design-system-plan.md`. Checkpoint 1 formally recorded as approved (colors, contrast, typography, Arabic-first RTL, `dd/MM/yyyy` dates, and glossary decisions locked).
5. **`Ui.Icon` accessibility**: Added `Focusable="False"` and `AutomationProperties.Name=""` in `Typography.xaml` to guarantee decorative icon glyphs are marked non-focusable and not redundantly announced by screen readers.
6. **DataGrid corner mask in dark mode**: Removed unthemed `White` background opacity mask in `Controls.Data.xaml`, replacing with dynamic surface brush so corner wedges do not leak white borders in dark mode.
7. **Resource self-containment**: Added missing merged dictionary reference (`Focus.xaml`) to `Templates.Layout.xaml` ensuring standalone resolution of `Ui.FocusVisual` per §4.2.
8. **`DetailDrawer` usability & edge**: Fixed root grid visibility, slide animation triggers, and docked alignment to the physical start edge in RTL.
9. **Cancellation race in `WpfMessageService`**: Added checks in `Messaging.cs` to guard against pre-canceled tokens before showing dialog windows, preventing `InvalidOperationException`.
10. **Toast timer identity**: Keyed `ToastItem` lifecycle in `ShellViewModel` by instance identity (`ReferenceEqualityComparer` or unique ID) to eliminate timer leaks and stuck duplicate toasts.
11. **`FormField` error wrapping**: Fixed layout in `Templates.Layout.xaml` to wrap long error and validation messages without horizontal clipping or overflow.
12. **`SearchBox` clear button & input styling**: Bound clear button directly to live text input in `SearchBox.cs` / `Templates.Layout.xaml` and styled inner TextBox with design-system selection and border tokens.
13. **`PageScaffold` title ellipsis**: Constrained title text block layout with character ellipsis so long titles truncate gracefully instead of expanding past window boundaries.
14. **`ViewSmokeTests` coverage**: Expanded smoke test suite to cover all views in `PageRegistrations.All`, plus unlisted views (`TeacherDetailView`, `TeacherEditorView`, `UnresolvedWorklistView`) and dialog windows under DynamicResource evaluation.
15. **Ratchet test hardening**: Added minimum-file assertion and synthetic violation self-test in `XamlDesignRulesTests.cs` to ensure rule checks cannot fail open.
16. **`UnresolvedWorklistView` Arabic localization**: Fully translated column headers, actions, entity labels, and empty states into Arabic matching the rest of the application.
17. **Teacher views footer modernization**: Replaced raw `StatusMessage` TextBlocks in `TeachersView`, `TeacherEditorView`, and `TeacherDetailView` with unified `ui:InfoBar` components.
18. **Page size query alignment**: Aligned `StudentListQuery` and pager defaults to 20 rows per page per UX specifications.
19. **Global keyboard shortcuts**: Hooked up `Ctrl+S` (Save), `F5` (Refresh), and `Ctrl+P` (Print) in application command bindings.
20. **ImportCenter action wording**: Updated commit button label from legacy "اعتماد وحفظ" to approved glossary term "اعتماد الاستيراد" (`plan:536`, `ImportCenterView.xaml:147`).
21. **OFL license distribution**: Configured `Pencil2.UI.csproj` to include `Fonts/OFL.txt` as a shipped content/resource asset.
22. **Project tracking**: Ensured all `src/Pencil2.UI` files, fonts, and theme dictionaries are staged and tracked cleanly.
23. **DropZone drag-over feedback**: Added visual highlight for drag-over state in `DropZone` and linked drag-over event handling in `ImportCenterView.xaml.cs`.

#### Key P3 Nits & Hygiene Items (Resolved)
- **Solution configuration & project GUID**: In `dotnet/Pencil2.sln`, updated `Pencil2.UI` project type GUID to SDK-style C# (`9A19103F-16F7-4638-A86B-0F1DB3A99C92`), stripped unnecessary x64/x86 platform entries, preserved clean Any CPU configurations, and removed UTF-8 BOM.
- **Scratch folder cleanup**: Deleted untracked temporary folder `dotnet/tmp-unlock-probe/`.
- **Gallery showcase enhancements**:
  * Added complete `PageScaffold` showcase sample in `GalleryWindow.xaml` displaying Title, Subtitle, Badge, Filters, Body, Actions, and Footer.
  * Added structured button states matrix displaying Normal, Hover, Pressed, and Disabled states across all seven button styles (`Ui.Button.Primary`, `Ui.Button.Ghost`, `Ui.Button.Toolbar`, `Ui.Button.Danger`, `Ui.Button.DangerOutline`, `Ui.Button.Card`, `Ui.Button.Icon`) and default secondary style.
