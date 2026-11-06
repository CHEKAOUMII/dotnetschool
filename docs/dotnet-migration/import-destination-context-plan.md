# Import Center — Fix "Destination school year or cycle is not specified"

> [!WARNING]
> **Superseded:** This document is superseded by the academic-context Single Source of Truth specification at [.scratch/ssot-academic-context/spec.md](../../.scratch/ssot-academic-context/spec.md). Manual inline switch-and-resume has been replaced by header top-bar destination selection, and date-derived local school year rules govern active session context.

Status: superseded.
Error shown in Import Center (`DESTINATION_CONTEXT_UNAVAILABLE`):

> تعذر التحقق من وجهة الحفظ الحالية (السنة الدراسية أو السلك التعليمي).
> Destination school year or cycle is not specified.

Requested UX change: add a **school-year select beside the school-stage (السلك) select** in the top bar.

## 1. Root cause (verified in code)

The import gate (`ImportPipeline.PreviewWithRowsAsync`, `ImportPreflight.Evaluate`) blocks when
`context.SchoolYear` **or** `context.CycleCode` is blank. `ImportCenterViewModel.RefreshStateAsync` (≈L339) builds
the context from two sources, and both can be empty:

| Part | Source | Why it is empty |
|---|---|---|
| `SchoolYear` | `ISchoolIdentityStore.GetAsync().SchoolYear` (`school_identity` key `school_year`) | `SchoolIdentity.Defaults.SchoolYear = ""`; the first-run setup does not set it; the only way to fill it is typing it in the settings-school page. No selector anywhere in the shell. |
| `CycleCode` | `IActorProvider.Current.CycleCode` → `AppSession._active` | `_active` stays `""` when the user has no allowed *supported* cycle. Also `ShellWindow.xaml` `CycleSwitch` has **no `SelectedItem` binding**, so even when a cycle is active the combo looks blank (see screenshot) and the user cannot tell. |

Secondary defects found on the way:

- `ShellWindow.xaml:179` binds `SwitcherLabel`, which does not exist on `ShellViewModel` (only the fallback text shows;
  resx key `Switcher.Label` already exists).
- `CycleSwitch_SelectionChanged` fires with a null item when `LoadCyclesAsync` clears/refills `CycleOptions`.
- Error text does not say *which* of the two is missing; the English detail is hard-coded in `ImportPipeline.cs:121`
  and the Arabic text duplicated in `ImportPreflight.cs:123` and `Strings.resx:148`.

## 2. Target behaviour

1. Top bar shows two selects side by side: **السنة الدراسية** (new) and **السلك**. Both always show the active value.
2. A school year is always resolved at startup (persisted choice → else current academic year), so the import gate
   can only fail if the user has no allowed cycle — in which case the message says so explicitly.
3. Changing either select re-navigates the current page (same hard barrier as the existing cycle switch), so Import Center
   re-reads its context.
4. Error text names the missing part (year / cycle / both), in Arabic (default) and French.

## 3. Design

### 3.1 School-year provider (mirrors `ICycleProvider`)

- `Pencil2.App/Navigation/Navigation.cs`: add
  ```csharp
  public interface ISchoolYearProvider
  {
      Task<IReadOnlyList<string>> ListAsync(CancellationToken ct = default);
      Task<string?> GetActiveAsync(CancellationToken ct = default);
      Task SetActiveAsync(string schoolYear, CancellationToken ct = default);
  }
  ```
- `AppSession` implements it (it is already the single source for actor + cycle) and exposes `ActiveSchoolYear`.
  Register in `AppComposition.cs` next to the `ICycleProvider` line (≈L48).
- Active year is persisted in `school_identity.school_year` via `ISchoolIdentityStore` (existing key, so reports/letterhead
  keep working; no migration). `SetActiveAsync` validates with `StudentValidation.RequireSchoolYear` (`YYYY/YYYY`).
- `InitializeAfterLoginAsync`: load identity year; if blank/invalid, compute the current academic year
  (month ≥ September → `Y/Y+1`, else `Y-1/Y`; use `TimeProvider`, not `DateTime.Now`) and save it.
- Options list = union of: active year, distinct years already in `students` (add `ListSchoolYearsAsync` to
  `IStudentRepository` + `EfStudentRepository`), and current year ± 1. Sorted descending, de-duplicated.

### 3.2 Shell view-model

`ShellViewModel`:
- new ctor param `ISchoolYearProvider? schoolYears = null` (keep optional like `cycles`).
- `ObservableCollection<string> SchoolYearOptions`, `string? SelectedSchoolYear`, `string SchoolYearLabel`
  (resx `Switcher.SchoolYearLabel`), `string SwitcherLabel` (resx `Switcher.Label`, fixes the dangling binding).
- `LoadSchoolYearsAsync()` called in `App.OnStartup` right after `LoadCyclesAsync()`.
- `SwitchSchoolYearAsync(string)` → `SetActiveAsync` → reload options → re-navigate current page
  (extract the re-navigate block from `SwitchCycleAsync` into a private `RefreshCurrentPageAsync`).
- Add `SelectedCycle` (the option with `IsSelected`) so the cycle combo can use `SelectedItem`.
- Guard re-entrancy with an `_isLoadingSwitchers` flag so Clear/refill does not trigger a switch.

### 3.3 XAML (`Shell/ShellWindow.xaml`, ≈L178)

Inside the existing `StackPanel Grid.Column="3"`, add before the stage select:

```xml
<TextBlock Text="{Binding SchoolYearLabel}" VerticalAlignment="Center" Margin="0,0,6,0" />
<ComboBox x:Name="SchoolYearSwitch" Width="130" Margin="0,0,16,0"
          ItemsSource="{Binding SchoolYearOptions}"
          SelectedItem="{Binding SelectedSchoolYear, Mode=OneWay}"
          SelectionChanged="SchoolYearSwitch_SelectionChanged"
          AutomationProperties.Name="{Binding SchoolYearLabel}" />
```

and add `SelectedItem="{Binding SelectedCycle, Mode=OneWay}"` to `CycleSwitch`.
`ShellWindow.xaml.cs` gets a `SchoolYearSwitch_SelectionChanged` forwarder identical in shape to the cycle one
(code-behind stays logic-free). Use `FlowDirection=LeftToRight` on the year combo so `2025/2026` is not reordered by RTL.

### 3.4 Import Center

- `ImportCenterViewModel` ctor: take `ISchoolYearProvider`; build `ImportContext.SchoolYear` from
  `GetActiveAsync()` instead of `identity.SchoolYear` (institution code still from identity).
- Keep `RefreshStateAsync` fail-closed, but report the specific reason:
  - add `ImportErrorCodes`-neutral detail strings: `Import_Error_DESTINATION_YEAR_MISSING`,
    `Import_Error_DESTINATION_CYCLE_MISSING` (resx ar + fr).
  - `ImportPipeline.DestinationUnavailableDetails` becomes a function of the context (names the missing part).
  - `ImportPreflight` message uses the same helper instead of its own hard-coded Arabic string.
- When no cycle is allowed, show "لا يوجد سلك مسموح به لهذا المستخدم" and disable import cards (not a generic failure).

## 4. Files touched

| File | Change |
|---|---|
| `Pencil2.App/Navigation/Navigation.cs` | `ISchoolYearProvider` |
| `Pencil2.App/Services/Session.cs` | implement provider; init/persist/default year |
| `Pencil2.App/Services/AppComposition.cs` | DI registration; pass provider to Import Center |
| `Pencil2.App/Shell/ShellViewModel.cs` | year options/selection/switch, `SwitcherLabel`, `SelectedCycle`, re-entrancy guard |
| `Pencil2.App/Shell/ShellWindow.xaml(.cs)` | year select beside cycle select |
| `Pencil2.App/App.xaml.cs` | `LoadSchoolYearsAsync()` at startup |
| `Pencil2.App/ImportCenter/ImportCenterViewModel.cs` | context from provider; specific error |
| `Pencil2.Application/ImportCenter/ImportPipeline.cs`, `ImportPreflight.cs` | specific missing-part detail |
| `Pencil2.Application/Students/StudentPorts.cs`, `Pencil2.Infrastructure/Repositories/EfStudentRepository.cs` | `ListSchoolYearsAsync` |
| `Pencil2.App/Resources/Strings.resx`, `Strings.fr.resx` | new labels/errors |

## 5. Tests

- `AppSession`: blank identity year → current academic year computed and persisted; invalid input rejected;
  user with no supported cycle → `ActiveCycle` null and no year/cycle crash.
- `ShellViewModel`: loading options does not trigger a switch; switching year re-navigates once; selected year/cycle exposed.
- `ImportCenterViewModelTests`: context built from provider; missing year / missing cycle / both produce distinct messages;
  year switch changes the context on next navigation.
- `ImportPipelineTests` / `ImportPreflightPolicyTests`: blank year and blank cycle still `Block` (regression), message names the part.
- Manual: fresh DB → login → year select shows current year, stage select shows selected cycle → import
  `ListEleve_20261002.xlsx` (from the screenshot) previews without the destination error; change year → Import Center
  reloads and counts follow the selected year.

## 6. Order of work

1. `ISchoolYearProvider` + `AppSession` + repo `ListSchoolYearsAsync` (+ tests).
2. Shell VM + XAML (year select beside stage select; fix `SwitcherLabel`, `SelectedItem`).
3. Import Center context + specific error messages (+ resx ar/fr).
4. Run `dotnet test dotnet/` and the manual check above.

## 7. Open questions

- Should the active year persist in `school_identity.school_year` (proposed, zero migration) or in a new
  per-user setting? Proposed value also drives report letterheads, so one value avoids drift.
- Should non-admin roles be allowed to change the year? Proposed: yes for selection (it is a view filter),
  admin-only for creating years not already present in data.
